using System.Text.Encodings.Web;
using System.Text.Json;
using Rmb.RelayClient;
using Rmb.Tunnel.Security;

namespace Rmb.Tunnel;

public sealed partial class TunnelPeer(SecureConnection connection)
{
    // These JSON objects travel as data, outside an HTML document.
    internal static readonly JsonSerializerOptions WireJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly Lock _gate = new();
    private readonly Dictionary<int, TunnelStream> _streams = [];
    private bool _disconnected;

    public Task SendHelloAsync(string deviceName, CancellationToken cancellationToken) =>
        SendAsync(new { type = "hello", protocol = TunnelMessage.ProtocolVersion, deviceName }, cancellationToken);

    public Task SendHelloAsync(string deviceName, IReadOnlyList<string> features, CancellationToken cancellationToken)
    {
        _takesParts = features.Contains(TunnelFeatures.LargeMessages, StringComparer.Ordinal);
        return features.Count == 0
            ? SendHelloAsync(deviceName, cancellationToken)
            : SendAsync(new { type = "hello", protocol = TunnelMessage.ProtocolVersion, deviceName, features }, cancellationToken);
    }

    public Task SendApprovalsAsync(int pending, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pending);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pending, TunnelMessage.Approvals.MaxPending);
        return SendAsync(new { type = "approvals", pending }, cancellationToken);
    }

    public async Task<TunnelMessage?> ReceiveAsync(CancellationToken cancellationToken)
    {
        while (await connection.ReceiveAsync(cancellationToken) is { } payload)
        {
            TunnelMessage? message;
            bool confirm;
            try
            {
                (message, confirm) = TakePart(TunnelMessage.Parse(payload));
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException
                or KeyNotFoundException or FormatException)
            {
                throw new IOException("Invalid secure tunnel message.", exception);
            }

            if (confirm)
            {
                await SendAsync(new { type = "part-received" }, cancellationToken);
            }

            if (message is not null)
            {
                return message;
            }
        }

        return null;
    }

    /// <summary>Sends a chat entry (contract M3j-C1 §1.2); refuses an entry Parse would reject.</summary>
    public Task SendChatAsync(ChatEntry entry, CancellationToken cancellationToken) =>
        SendAsync(new { type = "chat", entry = ChatWireEntry.FromEntry(entry) }, cancellationToken);

    public Task SendCatalogAsync(IEnumerable<string> serverNames, CancellationToken cancellationToken) =>
        SendAsync(new { type = "catalog", servers = serverNames.Select(name => new { name }).ToArray() }, cancellationToken);

    public async Task<TunnelStream> OpenAsync(int streamId, string server, CancellationToken cancellationToken)
    {
        if (!TryAcceptStream(streamId, server, out var stream))
        {
            throw new IOException("The tunnel is offline or already has a stream for this server.");
        }

        try
        {
            await SendAsync(new { type = "open", stream = streamId, server }, cancellationToken);
            return stream;
        }
        catch
        {
            Remove(stream);
            stream.Dispose();
            throw;
        }
    }

    public bool TryAcceptStream(int streamId, string server, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out TunnelStream? stream)
    {
        lock (_gate)
        {
            if (_disconnected || _streams.ContainsKey(streamId) || _streams.Values.Any(existing => existing.Server == server))
            {
                stream = null;
                return false;
            }

            stream = new TunnelStream(this, streamId, server);
            _streams.Add(streamId, stream);
            return true;
        }
    }

    public Task ReceiveMcpAsync(TunnelMessage.Mcp message, CancellationToken cancellationToken)
    {
        TunnelStream? stream;
        lock (_gate)
        {
            stream = _streams.GetValueOrDefault(message.StreamId);
        }

        if (stream is null)
        {
            return RejectStreamAsync(message.StreamId, cancellationToken);
        }

        if (!stream.TryReceive(message.Message) && !stream.Disconnected.IsCancellationRequested)
        {
            // Never let one stream's receive backlog block the relay reader for all peers.
            return CloseAsync(stream, cancellationToken);
        }

        return Task.CompletedTask;
    }

    public void ReceiveClose(TunnelMessage.Close message)
    {
        TunnelStream? stream;
        lock (_gate)
        {
            _streams.Remove(message.StreamId, out stream);
        }

        stream?.Dispose();
    }

    public Task RejectStreamAsync(int streamId, CancellationToken cancellationToken) =>
        SendAsync(new { type = "close", stream = streamId }, cancellationToken);

    public async Task CloseAsync(TunnelStream stream, CancellationToken cancellationToken)
    {
        var removed = Remove(stream);
        stream.Dispose();
        if (removed)
        {
            await RejectStreamAsync(stream.Id, cancellationToken);
        }
    }

    internal async Task SendMcpAsync(int streamId, JsonElement message, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new { type = "mcp", stream = streamId, message }, WireJson);
        if (payload.Length > RelaySession.MaxPayloadBytes)
        {
            if (await TrySendPartsAsync(streamId, message, cancellationToken))
            {
                return;
            }

            if (!message.TryGetProperty("id", out var id)
                || (!message.TryGetProperty("result", out _) && !message.TryGetProperty("error", out _)))
            {
                throw new IOException("An MCP message exceeds the 1 MiB tunnel limit.");
            }

            // A large result can fail the request without interrupting the rest of the session.
            await SendOversizedResponseAsync(streamId, id, cancellationToken);
            return;
        }

        await connection.SendAsync(payload, cancellationToken);
    }

    private Task SendOversizedResponseAsync(int streamId, JsonElement id, CancellationToken cancellationToken) =>
        SendAsync(new
        {
            type = "mcp",
            stream = streamId,
            message = new
            {
                jsonrpc = "2.0",
                id,
                error = new { code = -32000, message = "The MCP response exceeds the 1 MiB tunnel limit." },
            },
        }, cancellationToken);

    private Task SendAsync<T>(T frame, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(frame, WireJson);
        if (payload.Length > RelaySession.MaxPayloadBytes)
        {
            throw new IOException("The message exceeds the 1 MiB tunnel limit.");
        }

        return connection.SendAsync(payload, cancellationToken);
    }

    private bool Remove(TunnelStream stream)
    {
        lock (_gate)
        {
            return _streams.TryGetValue(stream.Id, out var current)
                && current == stream && _streams.Remove(stream.Id);
        }
    }

    public void Disconnect()
    {
        TunnelStream[] streams;
        lock (_gate)
        {
            _disconnected = true;
            streams = _streams.Values.ToArray();
            _streams.Clear();
        }

        _offline.Cancel();
        foreach (var stream in streams)
        {
            stream.Dispose();
        }
    }
}

