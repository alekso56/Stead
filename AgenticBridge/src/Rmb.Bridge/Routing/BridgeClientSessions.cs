using System.Diagnostics;
using System.Runtime.CompilerServices;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Rmb.Bridge.Routing;

internal sealed class BridgeClientSessions
{
    internal static IReadOnlyList<string> ListChangedMethods { get; } =
    [
        NotificationMethods.ToolListChangedNotification,
        NotificationMethods.ResourceListChangedNotification,
        NotificationMethods.PromptListChangedNotification,
    ];

    // McpServer owns its transport lifetime. An idle session should be collectible after it closes.
    private readonly ConditionalWeakTable<McpServer, object> _sessions = new();
    private readonly object _present = new();

    public McpMessageHandler TrackConnectedClients(McpMessageHandler next) => (context, cancellationToken) =>
    {
        if (context.JsonRpcMessage is JsonRpcNotification { Method: NotificationMethods.InitializedNotification }
            or JsonRpcRequest { Method: RequestMethods.ServerDiscover })
        {
            _sessions.TryAdd(context.Server, _present);
        }

        return next(context, cancellationToken);
    };

    public Task BroadcastListChangesAsync() => Task.WhenAll(_sessions.Select(entry => NotifyAsync(entry.Key)));

    public void Clear() => _sessions.Clear();

    private async Task NotifyAsync(McpServer session)
    {
        try
        {
            foreach (var method in ListChangedMethods)
            {
                await session.SendNotificationAsync(method).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is IOException or McpException or InvalidOperationException or OperationCanceledException)
        {
            // The client can close between enumerating the sessions and sending the notification.
            _sessions.Remove(session);
            Trace.TraceInformation("Could not send Bridge list changes to an AI session: {0}", exception.Message);
        }
    }
}
