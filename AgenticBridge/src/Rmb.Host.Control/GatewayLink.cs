using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Rmb.Host.Control;

/// <summary>Forwards server-to-client messages from one inner client to its guarded MCP session.</summary>
public sealed class GatewayLink
{
    private readonly AsyncLocal<McpServer?> _requestClient = new();
    private readonly HashSet<McpServer> _activeRequests = new(ReferenceEqualityComparer.Instance);
    private McpServer? _notificationTarget;
    private McpServer? _legacyClient;

    internal GatewayLink()
    {
        InnerClientOptions = new McpClientOptions
        {
            Capabilities = new ClientCapabilities
            {
                Elicitation = new ElicitationCapability { Form = new(), Url = new() },
            },
        };
        InnerClientOptions.Handlers.NotificationHandlers =
        [
            new(NotificationMethods.ToolListChangedNotification, ForwardNotificationAsync),
            new(NotificationMethods.ResourceListChangedNotification, ForwardNotificationAsync),
            new(NotificationMethods.PromptListChangedNotification, ForwardNotificationAsync),
            new(NotificationMethods.ProgressNotification, ForwardNotificationAsync),
        ];
#pragma warning disable MCP9005 // Sampling is deprecated from protocol 2026-07-28 (SEP-2577) but forwarding still supports older clients (R12).
        InnerClientOptions.Handlers.SamplingHandler = (request, _, cancellationToken) => ForwardSamplingAsync(request, cancellationToken);
#pragma warning restore MCP9005
        InnerClientOptions.Handlers.ElicitationHandler = ForwardElicitationAsync;
    }

    /// <summary>Options to use when connecting the inner client for this link.</summary>
    public McpClientOptions InnerClientOptions { get; }

    internal McpMessageHandler ObserveClient(McpMessageHandler next) => (message, cancellationToken) =>
    {
        Interlocked.CompareExchange(ref _notificationTarget, message.Server, null);
        if (message.JsonRpcMessage is JsonRpcRequest { Method: RequestMethods.Initialize })
        {
            Volatile.Write(ref _legacyClient, message.Server);
        }

        return next(message, cancellationToken);
    };

    internal static async ValueTask<TResult> ForwardAsync<TParams, TResult>(GatewayLink? link, McpServer client,
        TParams parameters, Func<TParams, CancellationToken, ValueTask<TResult>> send, CancellationToken cancellationToken)
    {
        if (link is null)
        {
            return await send(parameters, cancellationToken).ConfigureAwait(false);
        }

        // The SDK can resolve input requests while awaiting the inner call. Keep the outer request's
        // capabilities and continuation available to those callbacks, even with overlapping requests.
        var previous = link._requestClient.Value;
        link._requestClient.Value = client;
        lock (link._activeRequests)
        {
            link._activeRequests.Add(client);
        }

        try
        {
            return await send(parameters, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (link._activeRequests)
            {
                link._activeRequests.Remove(client);
            }

            link._requestClient.Value = previous;
        }
    }

    private async ValueTask ForwardNotificationAsync(JsonRpcNotification notification, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _notificationTarget) is { } client)
        {
            // Each link has one client on each side. Forwarded request params retain the caller's
            // progress token, so notifications already carry the token expected by that client.
            await client.SendMessageAsync(new JsonRpcNotification { Method = notification.Method, Params = notification.Params },
                cancellationToken).ConfigureAwait(false);
        }
    }

#pragma warning disable MCP9005 // Sampling is deprecated from protocol 2026-07-28 (SEP-2577) but forwarding still supports older clients (R12).
    private ValueTask<CreateMessageResult> ForwardSamplingAsync(CreateMessageRequestParams? request, CancellationToken cancellationToken)
    {
        var client = GetRequestClient();
        if (client?.ClientCapabilities?.Sampling is null)
        {
            throw new UnsupportedClientRequestException("Sampling is not supported by the gate client.");
        }

        return client.SampleAsync(request ?? throw new McpProtocolException("Sampling parameters are required.", McpErrorCode.InvalidParams),
            cancellationToken);
    }
#pragma warning restore MCP9005

    private ValueTask<ElicitResult> ForwardElicitationAsync(ElicitRequestParams? request, CancellationToken cancellationToken)
    {
        var client = GetRequestClient();
        if (client?.ClientCapabilities?.Elicitation is not { } capability)
        {
            throw new UnsupportedClientRequestException("Elicitation is not supported by the gate client.");
        }

        if (request is null)
        {
            throw new McpProtocolException("Elicitation parameters are required.", McpErrorCode.InvalidParams);
        }

        if ((request.Mode == "form" && capability.Form is null) || (request.Mode == "url" && capability.Url is null))
        {
            throw new UnsupportedClientRequestException("The requested elicitation mode is not supported by the gate client.");
        }

        return client.ElicitAsync(request, cancellationToken);
    }

    private McpServer? GetRequestClient()
    {
        if ((_requestClient.Value ?? Volatile.Read(ref _legacyClient)) is { } client)
        {
            return client;
        }

        // Legacy callbacks can arrive independently of the forwarding task, with no originating
        // request ID. A newer client declares capabilities per request, so only use an unambiguous match.
        lock (_activeRequests)
        {
            return _activeRequests.Count == 1 ? _activeRequests.First() : null;
        }
    }

    internal sealed class UnsupportedClientRequestException(string message)
        : McpProtocolException(message, McpErrorCode.MethodNotFound);
}
