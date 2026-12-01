using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Rmb.Bridge.Routing;

internal sealed class RemoteServer
{
    private readonly object _gate = new();
    private readonly LinkedList<ActiveRequest> _requests = new();
    private readonly Dictionary<ProgressToken, ActiveRequest> _progress = new();
    private readonly CancellationTokenSource _stop = new();
    private int _stopStarted;

    public RemoteServer(McpClient client, CancellationToken disconnected)
    {
        Client = client;
        Disconnected = disconnected;
        Stopped = _stop.Token;
    }

    public McpClient Client { get; }
    public CancellationToken Disconnected { get; }
    public CancellationToken Stopped { get; }
    public bool IsOffline => Disconnected.IsCancellationRequested || Stopped.IsCancellationRequested || Client.Completion.IsCompleted;
    public bool IsRemoving { get; set; }

    public bool TryBeginStop() => Interlocked.Exchange(ref _stopStarted, 1) == 0;
    public Task StopAsync() => _stop.CancelAsync();

    public async Task<TResult> SendAsync<TResult>(Func<CancellationToken, ValueTask<TResult>> send, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, Disconnected, Stopped);
        linked.Token.ThrowIfCancellationRequested();
        return await send(linked.Token).AsTask().WaitAsync(linked.Token).ConfigureAwait(false);
    }

    public async Task<TResult> ForwardAsync<TResult>(
        McpServer session,
        RequestParams parameters,
        Func<CancellationToken, ValueTask<TResult>> send,
        CancellationToken cancellationToken)
    {
        return await SendAsync(async token =>
        {
            var originalToken = parameters.ProgressToken;
            var remoteToken = originalToken.HasValue ? new ProgressToken(Guid.NewGuid().ToString("N")) : (ProgressToken?)null;
            if (remoteToken.HasValue)
            {
                parameters.Meta = parameters.Meta?.DeepClone().AsObject() ?? new();
                parameters.Meta["progressToken"] = JsonSerializer.SerializeToNode(remoteToken.Value, McpJsonUtilities.DefaultOptions);
            }

            var active = new ActiveRequest(session, originalToken, token);
            LinkedListNode<ActiveRequest> node;
            lock (_gate)
            {
                node = _requests.AddLast(active);
                if (remoteToken.HasValue)
                {
                    _progress.Add(remoteToken.Value, active);
                }
            }

            try
            {
                return await send(token).ConfigureAwait(false);
            }
            finally
            {
                lock (_gate)
                {
                    _requests.Remove(node);
                    if (remoteToken.HasValue)
                    {
                        _progress.Remove(remoteToken.Value);
                    }
                }
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    public ActiveRequest? GetLatestRequest()
    {
        lock (_gate)
        {
            for (var node = _requests.Last; node is not null; node = node.Previous)
            {
                if (!node.Value.CancellationToken.IsCancellationRequested)
                {
                    return node.Value;
                }
            }
        }

        return null;
    }

    public async ValueTask ForwardProgressAsync(JsonRpcNotification notification, CancellationToken cancellationToken)
    {
        var progress = notification.Params?.Deserialize<ProgressNotificationParams>(McpJsonUtilities.DefaultOptions);
        if (progress is null)
        {
            return;
        }

        ActiveRequest? active;
        lock (_gate)
        {
            _progress.TryGetValue(progress.ProgressToken, out active);
        }

        if (active?.ProgressToken is { } token && !active.CancellationToken.IsCancellationRequested)
        {
            progress.ProgressToken = token;
            using var forwarding = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, active.CancellationToken);
            await active.Session.NotifyProgressAsync(progress, forwarding.Token).ConfigureAwait(false);
        }
    }

    internal sealed record ActiveRequest(McpServer Session, ProgressToken? ProgressToken, CancellationToken CancellationToken);
}
