using System.IO.Pipes;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Rmb.Bridge.Images;
using Rmb.Bridge.Naming;
using Rmb.Bridge.Routing;
using Rmb.RelayClient;
using RelayLink = Rmb.RelayClient.RelayClient;

namespace Rmb.Bridge.App;

public static class BridgeService
{
    public static Task RunAsync(string directory, CancellationToken cancellationToken) =>
        RunAsync(directory, ready: null, cancellationToken);

    internal static async Task RunAsync(
        string directory, TaskCompletionSource<BridgeSession>? ready, CancellationToken cancellationToken)
    {
        var settings = DeviceStorage.Read<BridgeSettings>(BridgeSettings.PathIn(directory));
        var httpSettings = HttpEndpointSettings.Read(directory);
        using var identity = DeviceIdentity.LoadOrCreate(directory);
        using var certificate = identity.CreateCertificate();
        var pipeName = BridgePipe.NameFor(directory);
        using var serviceLock = new FileStream(Path.Combine(directory, "serve.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
        var store = new PairedTargetStore(directory);
        var targets = new BridgeTargets(settings.DeviceName, certificate, store,
            ready is null ? WriteApprovals : null, ready is null ? WriteConsoleLine : null);
        await using var bridge = new BridgeServer(
            new ToolNameRegistry(new JsonFileAliasStore(Path.Combine(directory, "aliases.json"))),
            targets.WaitForInitialCatalogAsync, targets.WaitForTargetAsync)
        {
            OfferChatInstructions = settings.ChatWithOwners,
            Images = new ImageTransfer(BridgeImageSettings.Read(directory)),
        };
        bridge.ToolsListed = targets.ToolsListed;

        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await targets.ReloadAsync(bridge, lifetime.Token);
        var pairing = ready is null ? null : new BridgePairing(directory);
        await using var desktop = pairing is null ? null : new BridgeSession(directory, bridge, targets, store, pairing);
        var tasks = new List<Task>
        {
            ConnectTargetsAsync(bridge, targets, settings, identity, pairing, lifetime.Token),
            ServePipeAsync(bridge, pipeName, lifetime.Token),
        };

        try
        {
            if (httpSettings is not null)
            {
                if (desktop is null)
                {
                    tasks.Add(BridgeHttpEndpoint.RunAsync(bridge, httpSettings, lifetime.Token));
                }
                else
                {
                    await desktop.StartHttpAsync(httpSettings, lifetime.Token);
                }
            }

            if (desktop is not null && !tasks.Any(task => task.IsCompleted))
            {
                ready!.TrySetResult(desktop);
            }

            await Task.WhenAny(tasks);
            // Propagate the cause before cancelling the other service loops.
            await Task.WhenAll(tasks.Where(task => task.IsCompleted));
        }
        finally
        {
            await lifetime.CancelAsync();
            try
            {
                await Task.WhenAll(tasks);
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
            {
                // Cancellation drains the named pipe listener and relay reload loop.
            }
        }
    }

    private static void WriteApprovals(string alias, int pending) =>
        WriteConsoleLine(FormattableString.Invariant($"TARGET {alias} APPROVALS {pending}"));

    private static void WriteConsoleLine(string line)
    {
        var output = Console.Out;
        output.WriteLine(line);
        output.Flush();
    }

    private static async Task ConnectTargetsAsync(
        BridgeServer bridge, BridgeTargets targets, BridgeSettings settings, DeviceIdentity identity, BridgePairing? pairing,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var relay = RelayLink.Start(settings.RelayUrl, identity, settings.DeviceName,
                async (session, relayEvent, token) =>
                {
                    await targets.OnRelayEventAsync(bridge, session, relayEvent, token);
                    if (pairing is not null)
                    {
                        await pairing.ObserveAsync(relayEvent);
                    }
                },
                Console.Error.WriteLine);
            if (pairing is not null)
            {
                pairing.ServiceRelay = relay;
            }

            using var changes = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await changes.WaitForNextTickAsync(cancellationToken))
            {
                await targets.ReloadAsync(bridge, cancellationToken);
            }
        }
        finally
        {
            await targets.WaitForSessionsAsync();
        }
    }

    private static async Task ServePipeAsync(BridgeServer bridge, string pipeName, CancellationToken cancellationToken)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var sessions = new List<Task>();
        try
        {
            while (true)
            {
                var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try
                {
                    await pipe.WaitForConnectionAsync(lifetime.Token);
                }
                catch
                {
                    await pipe.DisposeAsync();
                    throw;
                }

                sessions.RemoveAll(task => task.IsCompletedSuccessfully);
                sessions.Add(ServeClientAsync(bridge, pipe, lifetime.Token));
            }
        }
        finally
        {
            await lifetime.CancelAsync();
            await Task.WhenAll(sessions);
        }
    }

    private static async Task ServeClientAsync(BridgeServer bridge, NamedPipeServerStream pipe, CancellationToken cancellationToken)
    {
        await using (pipe)
        {
            try
            {
                await using var server = McpServer.Create(new StreamServerTransport(pipe, pipe), bridge.CreateServerOptions());
                await server.RunAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The service is stopping.
            }
            catch (Exception exception) when (exception is IOException or McpException or JsonException)
            {
                Console.Error.WriteLine($"Named pipe MCP session ended: {exception.Message}");
            }
        }
    }
}

