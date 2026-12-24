using System.IO.Pipelines;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Rmb.Host.Control;
using Rmb.Host.Core;
using Rmb.Host.Files;
using Rmb.Host.Servers;
using Rmb.RelayClient;
using Rmb.Tunnel;
using Rmb.Tunnel.Security;

namespace Rmb.Host;

internal sealed class HostSharing(
    HostSettings settings, HostCatalog catalog, X509Certificate2 certificate, HostPairing pairing,
    HostApprovalPrompt prompt, ActivityLog activityLog, TimeProvider clock, ConfiguredServerSupervisor configuredServers,
    Action<bool> pauseChanged, Action<ConnectedDevice, bool, string?> sessionChanged,
    Action<ConfiguredServer, string?> availabilityChanged, Action<string> write, Action<string> report, HostEngine engine)
{
    private const string Paused = "paused";
    private const int PausedNoticeLimit = 10;
    private const string Idle = "idle";
    private const string CatalogChanged = "catalog";
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan PausedNoticeInterval = TimeSpan.FromSeconds(1);

    private readonly Lock _gate = new();
    private readonly string _pausePath = PausePath(settings.DataDirectory);
    private readonly Dictionary<string, PeerSessions> _peers = new(StringComparer.Ordinal);
    private readonly List<Task> _sessions = [];
    private readonly TimeSpan _idleTimeout = TimeSpan.FromSeconds(settings.IdleTimeoutSeconds);
    private readonly TimeSpan _approvalTimeout = TimeSpan.FromSeconds(settings.ApprovalTimeoutSeconds);
    private HostCatalog _catalog = catalog;
    private bool _paused = ReadPause(PausePath(settings.DataDirectory));

    public bool IsPaused
    {
        get
        {
            lock (_gate)
            {
                return _paused;
            }
        }
    }

    public async Task PauseAsync()
    {
        var closing = Task.CompletedTask;
        try
        {
            lock (_gate)
            {
                _paused = true;
                StopAll(Paused);
                closing = Task.WhenAll(_sessions);
                pauseChanged(true);
                DeviceStorage.Write(_pausePath, true);
            }
        }
        finally
        {
            await closing.ConfigureAwait(false);
        }
    }

    public void Resume()
    {
        lock (_gate)
        {
            File.Delete(_pausePath);
            _paused = false;
            pauseChanged(false);
        }
    }

    public Task ReplaceCatalogAsync(HostCatalog catalog)
    {
        lock (_gate)
        {
            _catalog = catalog;
            StopAll(CatalogChanged);
            return Task.WhenAll(_sessions);
        }
    }

    public void OnRelayEvent(RelaySession relay, RelayEvent relayEvent)
    {
        lock (_gate)
        {
            switch (relayEvent)
            {
                case RelayEvent.Data(var peerId, var payload) when _paused && pairing.FindPeer(peerId) is not null:
                    NoticeWhilePaused(relay, peerId, payload);
                    break;
                case RelayEvent.Data(var peerId, var payload) when !_paused && pairing.FindPeer(peerId) is { } peer:
                    Receive(relay, peer, payload);
                    break;
                case RelayEvent.PairRevoked(var peerId):
                    if (_peers.Remove(peerId, out var revoked))
                    {
                        revoked.Current?.Stop("revoked");
                    }

                    break;
                case RelayEvent.PeerStatus(var peerId, false):
                    StopPeer(peerId, "peer_offline");
                    break;
                case RelayEvent.DataRefused(var peerId, var reason):
                    StopPeer(peerId, reason);
                    break;
                case RelayEvent.Disconnected:
                    StopAll("relay_offline");
                    break;
            }
        }
    }

    private void NoticeWhilePaused(RelaySession relay, string peerId, ReadOnlyMemory<byte> payload)
    {
        if (!RelayTlsStream.TryReadFrame(payload, out var number, out _))
        {
            return;
        }

        if (!_peers.TryGetValue(peerId, out var sessions))
        {
            sessions = new PeerSessions();
            _peers.Add(peerId, sessions);
        }

        var now = clock.GetTimestamp();
        while (sessions.NoticeTimestamps.TryPeek(out var oldest)
            && clock.GetElapsedTime(oldest, now) >= PausedNoticeInterval)
        {
            sessions.NoticeTimestamps.Dequeue();
        }

        if (sessions.NoticeTimestamps.Count >= PausedNoticeLimit || !sessions.Noticed.Add(number))
        {
            return;
        }

        sessions.NoticeTimestamps.Enqueue(now);
        sessions.Seen.Add(number);
        _sessions.RemoveAll(task => task.IsCompletedSuccessfully);
        _sessions.Add(SendPausedNoticeAsync(relay, peerId, number));
    }

    private async Task SendPausedNoticeAsync(RelaySession relay, string peerId, uint number)
    {
        using var deadline = new CancellationTokenSource(CloseTimeout);
        try
        {
            await relay.SendDataAsync(peerId, RelayTlsStream.CreateNotice(number, Paused), deadline.Token);
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException)
        {
            report($"Could not send a paused notice to {peerId}: {exception.Message}");
        }
    }

    public Task WaitForSessionsAsync()
    {
        lock (_gate)
        {
            return Task.WhenAll(_sessions);
        }
    }

    private void Receive(RelaySession relay, RelayPeer peer, ReadOnlyMemory<byte> payload)
    {
        if (!RelayTlsStream.TryReadFrame(payload, out var number, out var bytes))
        {
            return;
        }

        if (!_peers.TryGetValue(peer.DeviceId, out var sessions))
        {
            sessions = new PeerSessions();
            _peers.Add(peer.DeviceId, sessions);
        }

        if (sessions.Current?.Transport.SessionNumber == number)
        {
            sessions.Current.Transport.Receive(bytes);
            return;
        }

        if (!sessions.Seen.Add(number))
        {
            return;
        }

        sessions.Current?.Stop("replaced");
        // A new attempt has its own gate even if the previous session is still cleaning up.
        var attempt = new SessionAttempt(new RelayTlsStream(relay, peer.DeviceId, number),
            new Caller(peer.DeviceId, peer.DeviceName), new ApprovalGate(prompt, activityLog, clock, _approvalTimeout), clock,
            _catalog, engine);
        sessions.Current = attempt;
        _sessions.RemoveAll(task => task.IsCompletedSuccessfully);
        _sessions.Add(RunSessionAsync(peer, attempt));
        attempt.Transport.Receive(bytes);
    }

    private async Task RunSessionAsync(RelayPeer peer, SessionAttempt attempt)
    {
        using var transport = attempt.Transport;
        var established = false;
        var reason = "peer_closed";
        var device = new ConnectedDevice(peer.DeviceId, peer.DeviceName);
        try
        {
            await using var connection = await transport.AcceptAsync(certificate, peer.PublicKey, CancellationToken.None);
            if (!attempt.TryEstablish())
            {
                return;
            }

            established = true;
            write($"SESSION OPEN {peer.DeviceId} {connection.Protocol} {connection.CipherSuite}");
            sessionChanged(device, true, null);
            await ServeSessionAsync(attempt, connection, device);
        }
        catch (Exception exception) when (exception is IOException or AuthenticationException or TimeoutException or FormatException
            || (exception is ObjectDisposedException && attempt.StopReason is not null))
        {
            reason = exception switch
            {
                TimeoutException => "handshake_timeout",
                AuthenticationException or FormatException => "authentication",
                _ => "transport",
            };

            if (attempt.StopReason is null)
            {
                report($"Secure session with {peer.DeviceId} ended: {exception.Message}");
            }
        }
        finally
        {
            attempt.Finish();
            if (established)
            {
                var closeReason = attempt.StopReason ?? reason;
                write($"SESSION CLOSED {peer.DeviceId} {closeReason}");
                sessionChanged(device, false, closeReason);
            }
        }
    }

    private async Task ServeSessionAsync(SessionAttempt attempt, SecureConnection connection, ConnectedDevice device)
    {
        var tunnel = new TunnelPeer(connection);
        using var idleStop = new CancellationTokenSource();
        var idle = attempt.WatchIdleAsync(_idleTimeout, idleStop.Token);
        var serving = ServeTunnelAsync(tunnel, attempt, device, idleStop);
        try
        {
            if (await Task.WhenAny(serving, attempt.Stopped) == serving)
            {
                await serving;
                return;
            }

            try
            {
                await EndChatAsync(attempt);
                attempt.StopCalls();
                if (attempt.StopReason is Paused or Idle or CatalogChanged)
                {
                    // Send the TLS close before cancelling stream writes, which can abort the connection.
                    // The Bridge can then drop its streams and retry without changing pairing.
                    using var deadline = new CancellationTokenSource(CloseTimeout);
                    using var abort = deadline.Token.Register(attempt.Transport.Dispose);
                    await attempt.PublishingChat.WaitAsync(deadline.Token);
                    await connection.DisposeAsync();
                }
            }
            catch (Exception exception) when (exception is IOException or AuthenticationException
                or OperationCanceledException or ObjectDisposedException)
            {
                report($"Could not notify {attempt.Caller.DeviceId} of session close: {exception.Message}");
            }
            finally
            {
                attempt.Transport.Dispose();
                tunnel.Disconnect();
                await serving;
            }
        }
        finally
        {
            idleStop.Cancel();
            await idle;
        }
    }

    private async Task ServeTunnelAsync(TunnelPeer tunnel, SessionAttempt attempt, ConnectedDevice device,
        CancellationTokenSource idleStop)
    {
        var streams = new List<Task>();
        var publishingApprovals = Task.CompletedTask;
        using var chatStop = new CancellationTokenSource();
        var catalogSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var first = await tunnel.ReceiveAsync(CancellationToken.None);
            if (first is null)
            {
                return;
            }

            if (first is not TunnelMessage.Hello hello)
            {
                throw new IOException("The secure session did not start with a hello message.");
            }

            attempt.Copies = hello.Features.Contains(TunnelFeatures.Images, StringComparer.Ordinal);
            var offerChat = ChatNegotiation.HostOffersChat(hello.Features, attempt.Catalog.Names);
            if (offerChat)
            {
                var chat = new SessionChat(device, settings.DeviceName, clock, engine);
                if (!attempt.TryStartChat(chat, tunnel, catalogSent.Task, chatStop.Token))
                {
                    return;
                }
            }

            await tunnel.SendHelloAsync(settings.DeviceName,
                offerChat ? [TunnelFeatures.LargeMessages, TunnelFeatures.Chat] : [TunnelFeatures.LargeMessages], CancellationToken.None);
            var names = attempt.Chat is null ? attempt.Catalog.Names : [.. attempt.Catalog.Names, ChatServer.Name];
            await tunnel.SendCatalogAsync(names, CancellationToken.None);
            catalogSent.SetResult();
            if (hello.Features.Contains(TunnelFeatures.Approvals, StringComparer.Ordinal))
            {
                var approvals = new SessionApprovals();
                attempt.ApprovalUpdates = approvals;
                publishingApprovals = approvals.PublishAsync(tunnel, attempt.Transport);
            }

            while (await tunnel.ReceiveAsync(CancellationToken.None) is { } message)
            {
                switch (message)
                {
                    case TunnelMessage.Open(var streamId, var server):
                        if (attempt.StopReason is null && names.Contains(server, StringComparer.Ordinal)
                            && tunnel.TryAcceptStream(streamId, server, out var stream))
                        {
                            streams.RemoveAll(task => task.IsCompletedSuccessfully);
                            streams.Add(ServeStreamAsync(tunnel, stream, attempt));
                        }
                        else
                        {
                            await tunnel.RejectStreamAsync(streamId, CancellationToken.None);
                        }

                        break;
                    case TunnelMessage.Mcp mcp:
                        await tunnel.ReceiveMcpAsync(mcp, CancellationToken.None);
                        break;
                    case TunnelMessage.Close close:
                        tunnel.ReceiveClose(close);
                        break;
                    default:
                        throw new IOException("Unexpected message in the secure Host session.");
                }
            }
        }
        finally
        {
            idleStop.Cancel();
            try
            {
                await EndChatAsync(attempt);
            }
            finally
            {
                attempt.StopCalls();
                chatStop.Cancel();
                attempt.ApprovalUpdates?.Complete();
                tunnel.Disconnect();
                streams.Add(publishingApprovals);
                streams.Add(attempt.PublishingChat);
                await Task.WhenAll(streams);
            }
        }
    }

    private async Task EndChatAsync(SessionAttempt attempt)
    {
        if (attempt.Chat is { } chat)
        {
            try
            {
                await chat.EndAsync();
            }
            finally
            {
                engine.SetSessionChat(chat.Chat, active: false);
            }
        }
    }

    private async Task ServeStreamAsync(TunnelPeer tunnel, TunnelStream stream, SessionAttempt attempt)
    {
        var configured = attempt.Catalog.GetConfiguredServer(stream.Server);
        var link = attempt.Approvals.CreateLink();
        try
        {
            if (stream.Server == ChatServer.Name && attempt.Chat is { } chat)
            {
                await ServeChatAsync(stream, attempt, chat.Chat);
            }
            else if (stream.Server == "servers")
            {
                await ServeServersAsync(stream, attempt);
            }
            else if (configured is null)
            {
                await ServeBuiltInServerAsync(stream, attempt, link);
            }
            else
            {
                await ServeConfiguredServerAsync(tunnel, stream, attempt, configured, link);
            }
        }
        catch (ServerUnavailableException exception)
        {
            write($"SERVER UNAVAILABLE {stream.Server} {exception.Message}");
            if (configured is not null && !stream.Disconnected.IsCancellationRequested)
            {
                availabilityChanged(configured, exception.Message);
            }
        }
        catch (OperationCanceledException) when (stream.Disconnected.IsCancellationRequested)
        {
            // The stream or remote session closed.
        }
        catch (Exception exception) when (exception is IOException or McpException or JsonException)
        {
            var detail = configured is null && stream.Server != ChatServer.Name ? exception.Message : exception.GetType().Name;
            report($"{stream.Server} MCP session ended: {detail}");
        }
        finally
        {
            try
            {
                await tunnel.CloseAsync(stream, CancellationToken.None);
            }
            catch (IOException exception)
            {
                report($"Could not send the {stream.Server} stream close: {exception.Message}");
            }
        }
    }

    private async Task ServeChatAsync(TunnelStream stream, SessionAttempt attempt, OwnerChat chat)
    {
        var options = ChatServer.CreateOptions(chat, activityLog.Record, clock);
        var handler = options.Handlers.CallToolHandler!;
        options.Handlers.CallToolHandler = async (request, cancellationToken) =>
        {
            using var call = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stream.Disconnected, attempt.CallsStopped);
            attempt.RecordCall();
            return await handler(request, call.Token);
        };
        await using var server = McpServer.Create(new StreamServerTransport(stream, stream), options);
        await server.RunAsync(stream.Disconnected);
    }

    private async Task ServeServersAsync(TunnelStream stream, SessionAttempt attempt)
    {
        var tools = new ServersTools(engine, attempt.Caller, attempt.Approvals);
        var options = tools.CreateOptions();
        var handler = options.Handlers.CallToolHandler!;
        options.Handlers.CallToolHandler = async (request, cancellationToken) =>
        {
            using var call = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stream.Disconnected, attempt.CallsStopped);
            attempt.RecordCall();
            return await prompt.RunCallAsync(handler, request, attempt.ApprovalUpdates, attempt.Chat?.Chat, call.Token);
        };
        try
        {
            await using var server = McpServer.Create(new StreamServerTransport(stream, stream), options);
            await server.RunAsync(stream.Disconnected);
        }
        finally
        {
            tools.ReleaseUnsentResults();
        }
    }

    private async Task ServeConfiguredServerAsync(TunnelPeer tunnel, TunnelStream stream, SessionAttempt attempt,
        ConfiguredServer configured, GatewayLink link)
    {
        var processStopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var running = await configuredServers.StartAsync(configured, link, processStopped,
            reason => availabilityChanged(configured, reason), stream.Disconnected);
        // For stdio, let the supervisor observe the process exit and report the reason before
        // disposing the client and process. HTTP has no local process to observe.
        Task innerStopped = running.ProcessId is not null ? processStopped.Task : running.Client.Completion;
        var serving = ServeGuardedServerAsync(stream, attempt, running.Client, link);
        try
        {
            if (await Task.WhenAny(serving, innerStopped) == innerStopped)
            {
                await tunnel.CloseAsync(stream, CancellationToken.None);
            }
        }
        finally
        {
            await serving;
        }
    }

    private async Task ServeBuiltInServerAsync(TunnelStream stream, SessionAttempt attempt, GatewayLink link)
    {
        var requests = new Pipe();
        var responses = new Pipe();
        await using var innerInput = requests.Reader.AsStream();
        await using var clientOutput = requests.Writer.AsStream();
        await using var clientInput = responses.Reader.AsStream();
        await using var innerOutput = responses.Writer.AsStream();
        await using var innerServer = McpServer.Create(new StreamServerTransport(innerInput, innerOutput),
            attempt.Catalog.CreateServerOptions(stream.Server, new ImageTools(engine.ImagePreparer, attempt.Copies)));
        using var innerStop = CancellationTokenSource.CreateLinkedTokenSource(stream.Disconnected);
        var innerRun = innerServer.RunAsync(innerStop.Token);
        try
        {
            await using var inner = await McpClient.CreateAsync(new StreamClientTransport(clientOutput, clientInput), link.InnerClientOptions,
                cancellationToken: stream.Disconnected);
            await ServeGuardedServerAsync(stream, attempt, inner, link);
        }
        finally
        {
            innerStop.Cancel();
            try
            {
                await innerRun;
            }
            catch (OperationCanceledException) when (innerStop.IsCancellationRequested)
            {
                // The stream or guarded server has finished.
            }
        }
    }

    private async Task ServeGuardedServerAsync(TunnelStream stream, SessionAttempt attempt, McpClient inner, GatewayLink link)
    {
        var options = attempt.Approvals.CreateGuardedServerOptions(stream.Server, inner,
            attempt.Catalog.GetPolicy(stream.Server), attempt.Caller, link);
        if (options.Handlers.CallToolHandler is { } guardedCall)
        {
            var sessionStopped = attempt.CallsStopped;
            options.Handlers.CallToolHandler = async (request, cancellationToken) =>
            {
                using var call = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stream.Disconnected,
                    sessionStopped);
                attempt.RecordCall();
                return await prompt.RunCallAsync(guardedCall, request, attempt.ApprovalUpdates, attempt.Chat?.Chat, call.Token);
            };
        }

        await using var server = McpServer.Create(new StreamServerTransport(stream, stream), options);
        await server.RunAsync(stream.Disconnected);
    }

    private static string PausePath(string dataDirectory) => Path.Combine(dataDirectory, "sharing-paused.json");

    private static bool ReadPause(string path)
    {
        try
        {
            return DeviceStorage.Read<bool>(path);
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }

    private void StopPeer(string peerId, string reason)
    {
        if (_peers.TryGetValue(peerId, out var peer))
        {
            peer.Current?.Stop(reason);
            peer.Current = null;
        }
    }

    private void StopAll(string reason)
    {
        foreach (var peer in _peers.Values)
        {
            peer.Current?.Stop(reason);
            peer.Current = null;
        }
    }

    private sealed class PeerSessions
    {
        public HashSet<uint> Seen { get; } = [];
        public HashSet<uint> Noticed { get; } = [];
        public Queue<long> NoticeTimestamps { get; } = new(PausedNoticeLimit);
        public SessionAttempt? Current { get; set; }
    }

    private sealed class SessionAttempt(
        RelayTlsStream transport, Caller caller, ApprovalGate approvals, TimeProvider clock, HostCatalog catalog, HostEngine engine)
    {
        private readonly Lock _gate = new();
        private readonly TaskCompletionSource<string> _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CancellationTokenSource _callStop = new();
        private bool _established;
        private bool _finished;
        private long _lastCall;
        private SessionChat? _chat;
        private Task _publishingChat = Task.CompletedTask;

        public RelayTlsStream Transport { get; } = transport;
        public Caller Caller { get; } = caller;
        public ApprovalGate Approvals { get; } = approvals;
        /// <summary>The Bridge can copy images to and from its user's PC.</summary>
        public bool Copies { get; set; }
        public SessionApprovals? ApprovalUpdates { get; set; }
        public HostCatalog Catalog { get; } = catalog;
        public CancellationToken CallsStopped => _callStop.Token;
        public Task Stopped => _stopped.Task;
        public string? StopReason => _stopped.Task.IsCompletedSuccessfully ? _stopped.Task.Result : null;
        public SessionChat? Chat => Volatile.Read(ref _chat);
        public Task PublishingChat => Volatile.Read(ref _publishingChat);

        public bool TryStartChat(SessionChat chat, TunnelPeer tunnel, Task catalogSent, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                if (StopReason is not null)
                {
                    return false;
                }

                Volatile.Write(ref _publishingChat, chat.PublishAsync(tunnel, Transport, catalogSent, cancellationToken));
                Volatile.Write(ref _chat, chat);
                engine.SetSessionChat(chat.Chat, active: true);
                return true;
            }
        }

        public void StopCalls() => _callStop.Cancel();

        public bool TryEstablish()
        {
            lock (_gate)
            {
                if (StopReason is not null)
                {
                    return false;
                }

                _established = true;
                _lastCall = clock.GetTimestamp();
                return true;
            }
        }

        public void RecordCall()
        {
            lock (_gate)
            {
                if (StopReason is not null)
                {
                    throw new McpProtocolException("The secure session is closing.", McpErrorCode.InternalError);
                }

                _lastCall = clock.GetTimestamp();
            }
        }

        public void Stop(string reason)
        {
            lock (_gate)
            {
                if (_finished || StopReason is not null)
                {
                    return;
                }

                Approvals.RevokeGrants(Caller.DeviceId);
                if (Chat is { } chat)
                {
                    engine.SetSessionChat(chat.Chat, active: false);
                }

                _stopped.SetResult(reason);
                if (!_established)
                {
                    Transport.Dispose();
                }
            }
        }

        public void Finish()
        {
            lock (_gate)
            {
                _finished = true;
                Approvals.RevokeGrants(Caller.DeviceId);
                _callStop.Dispose();
            }
        }

        public async Task WatchIdleAsync(TimeSpan timeout, CancellationToken cancellationToken)
        {
            try
            {
                var remaining = timeout;
                while (true)
                {
                    await Task.Delay(remaining, clock, cancellationToken);
                    lock (_gate)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        remaining = timeout - clock.GetElapsedTime(_lastCall);
                        if (remaining <= TimeSpan.Zero)
                        {
                            Stop(Idle);
                            return;
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The session already ended.
            }
        }
    }
}
