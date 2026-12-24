using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Diagnostics;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Rmb.Bridge.Routing;
using Rmb.RelayClient;
using Rmb.Tunnel;

namespace Rmb.Bridge.App;

internal sealed class BridgeTargets(string deviceName, X509Certificate2 certificate, PairedTargetStore store,
    Action<string, int>? approvalsChanged, Action<string>? writeChatLine)
{
    private static readonly TimeSpan InitialRetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaximumRetryDelay = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan PausedRetryDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PausedNoticeInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan CallRetryLimit = TimeSpan.FromSeconds(8);
    // A configured server may spend up to 15 seconds initializing on the Host.
    private static readonly TimeSpan ServerInitializationLimit = TimeSpan.FromSeconds(20);

    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _storeUpdates = new(1);
    private readonly Dictionary<string, Target> _targets = new(StringComparer.Ordinal);
    private readonly HashSet<string> _online = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task> _workers = new(StringComparer.Ordinal);
    private TaskCompletionSource _catalogChanged = NewSignal();
    private Task? _startup;
    private RelaySession? _relay;
    private int _nextStreamId;

    internal BridgeChatLog ChatLog { get; } = new();

    internal void ToolsListed()
    {
        lock (_gate)
        {
            foreach (var target in _targets.Values)
            {
                if (target.Connection is { Tunnel: { } tunnel } online && IsCurrentSession(target, online, tunnel))
                {
                    online.Reopener?.ToolsListed();
                }
            }
        }
    }

    internal (PairedTarget Target, bool Online, int PendingApprovals, bool? UsesChat)[] Snapshot()
    {
        lock (_gate)
        {
            return _targets.Select(entry => (entry.Value.Pair, _online.Contains(entry.Key),
                entry.Value.Connection?.PendingApprovals ?? 0, entry.Value.Connection?.UsesChat)).ToArray();
        }
    }

    internal (PairedTarget Target, IReadOnlyList<ChatEntry> Entries)? ReadChat(string alias)
    {
        lock (_gate)
        {
            var target = _targets.Values.FirstOrDefault(candidate => candidate.Pair.Alias == alias);
            return target is null ? null : (target.Pair, ChatLog.For(alias));
        }
    }

    internal (PairedTarget Target, IReadOnlyList<ChatEntry> Entries)? ReadChatForPeer(string deviceId)
    {
        lock (_gate)
        {
            return _targets.TryGetValue(deviceId, out var target) ? (target.Pair, ChatLog.For(target.Pair.Alias)) : null;
        }
    }

    internal void SetChat(BridgeServer bridge, bool on)
    {
        lock (_gate)
        {
            bridge.OfferChatInstructions = on;
            if (_relay is not { } relay)
            {
                return;
            }

            foreach (var (peerId, target) in _targets)
            {
                if (_online.Contains(peerId))
                {
                    Stop(target);
                    Start(bridge, relay, target);
                }
            }
        }
    }

    public async Task ReloadAsync(BridgeServer bridge, CancellationToken cancellationToken)
    {
        await _storeUpdates.WaitAsync(cancellationToken);
        try
        {
            var current = store.Read().ToDictionary(target => target.Peer.DeviceId, StringComparer.Ordinal);
            lock (_gate)
            {
                var aliases = new List<(string OldAlias, string? NewAlias)>();
                foreach (var (peerId, target) in _targets.ToArray())
                {
                    var replacement = current.GetValueOrDefault(peerId);
                    if (replacement != target.Pair)
                    {
                        Stop(target);
                        _targets.Remove(peerId);
                        // Only carry chat history forward for the same pinned peer.
                        var newAlias = replacement is not null && replacement.Peer.PublicKey == target.Pair.Peer.PublicKey
                            ? replacement.Alias
                            : null;
                        if (target.Pair.Alias != newAlias)
                        {
                            aliases.Add((target.Pair.Alias, newAlias));
                        }
                    }
                }

                foreach (var (peerId, pair) in current)
                {
                    if (!_targets.ContainsKey(peerId))
                    {
                        bridge.TrackTarget(pair.Alias);
                        var target = new Target(pair);
                        _targets.Add(peerId, target);
                        if (_relay is { } relay && _online.Contains(peerId))
                        {
                            Start(bridge, relay, target);
                        }
                    }
                }

                if (aliases.Count > 0)
                {
                    ChatLog.UpdateAliases(aliases);
                }

                SignalCatalogChange();
            }
        }
        finally
        {
            _storeUpdates.Release();
        }
    }

    public Task WaitForInitialCatalogAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _startup ??= WaitForFirstCatalogAsync();
            return _startup.WaitAsync(cancellationToken);
        }
    }

    public async Task<TargetAvailability> WaitForTargetAsync(
        string alias, Func<bool> hasWorkingServer, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        Target target;
        OnlineConnection online;
        long noticeCount;
        lock (_gate)
        {
            if (_targets.Values.FirstOrDefault(candidate => candidate.Pair.Alias == alias)
                is not { Connection: { } connection } paired)
            {
                return TargetAvailability.Offline;
            }

            target = paired;
            online = connection;
            if (CanServeCall(online, hasWorkingServer))
            {
                return TargetAvailability.Ready;
            }

            noticeCount = online.PausedNoticeCount;
            online.RetryRequested.TrySetResult();
        }

        while (true)
        {
            Task changed;
            var remaining = CallRetryLimit - Stopwatch.GetElapsedTime(started);
            lock (_gate)
            {
                if (online.PausedNoticeCount != noticeCount)
                {
                    return TargetAvailability.Paused;
                }

                if (target.Connection != online)
                {
                    return TargetAvailability.Offline;
                }

                if (remaining <= TimeSpan.Zero)
                {
                    return online.LastPausedNotice is null ? TargetAvailability.Offline : TargetAvailability.Paused;
                }

                if (CanServeCall(online, hasWorkingServer))
                {
                    return TargetAvailability.Ready;
                }

                changed = _catalogChanged.Task;
            }

            try
            {
                await changed.WaitAsync(remaining, cancellationToken);
            }
            catch (TimeoutException)
            {
                // Read the current presence and pause state at the deadline.
            }
        }
    }

    private static bool CanServeCall(OnlineConnection online, Func<bool> hasWorkingServer) =>
        !online.AttemptRefused && (online.CatalogReady || hasWorkingServer());

    public async ValueTask OnRelayEventAsync(
        BridgeServer bridge, RelaySession relay, RelayEvent relayEvent, CancellationToken cancellationToken)
    {
        if (relayEvent is RelayEvent.PairRevoked(var revoked))
        {
            await RevokeAsync(revoked, cancellationToken);
            return;
        }

        lock (_gate)
        {
            switch (relayEvent)
            {
                case RelayEvent.Connected:
                    _relay = relay;
                    break;
                case RelayEvent.Disconnected:
                    _relay = null;
                    _online.Clear();
                    foreach (var target in _targets.Values)
                    {
                        Stop(target);
                    }

                    break;
                case RelayEvent.PeerStatus(var peerId, true):
                    _online.Add(peerId);
                    if (_targets.TryGetValue(peerId, out var onlineTarget) && onlineTarget.Connection is null)
                    {
                        Start(bridge, relay, onlineTarget);
                    }

                    break;
                case RelayEvent.PeerStatus(var peerId, false):
                    MarkOffline(peerId);
                    break;
                case RelayEvent.DataRefused(var peerId, "not_paired"):
                    MarkOffline(peerId);
                    break;
                case RelayEvent.DataRefused(var peerId, "peer_offline") when _targets.TryGetValue(peerId, out var refused)
                    && refused.Connection is { } connection:
                    var disconnected = connection.Tunnel;
                    connection.Tunnel = null;
                    connection.Transport?.Dispose();
                    disconnected?.Disconnect();
                    break;
                case RelayEvent.Data(var peerId, var payload) when _targets.TryGetValue(peerId, out var peer)
                    && peer.Connection is { Transport: { } attempt, AttemptRefused: false } pausedOnline
                    && RelayTlsStream.TryReadNotice(payload, out var sessionNumber, out var reason)
                    && attempt.SessionNumber == sessionNumber:
                    pausedOnline.AttemptRefused = true;
                    pausedOnline.CatalogReady = false;
                    pausedOnline.LastPausedNotice = Stopwatch.GetTimestamp();
                    pausedOnline.PausedNoticeCount++;
                    // This attempt answered the callers that woke it.
                    pausedOnline.RetryRequested = NewSignal();
                    attempt.Refuse(reason);
                    SignalCatalogChange();
                    break;
                case RelayEvent.Data(var peerId, var payload) when _targets.TryGetValue(peerId, out var recipient)
                    && recipient.Connection?.Transport is { } transport
                    && RelayTlsStream.TryReadFrame(payload, out var number, out var bytes)
                    && transport.SessionNumber == number:
                    transport.Receive(bytes);
                    break;
                case RelayEvent.ControlError(var reason):
                    Console.Error.WriteLine($"The relay reported an error: {reason}.");
                    break;
            }
        }
    }

    public Task WaitForSessionsAsync()
    {
        lock (_gate)
        {
            return Task.WhenAll(_workers.Values);
        }
    }

    private async Task RevokeAsync(string peerId, CancellationToken cancellationToken)
    {
        await _storeUpdates.WaitAsync(cancellationToken);
        try
        {
            lock (_gate)
            {
                _online.Remove(peerId);
                if (_targets.Remove(peerId, out var target))
                {
                    Stop(target);
                    ChatLog.Remove(target.Pair.Alias);
                }
            }

            // The pairing CLI may have saved the target since the last reload.
            await store.RemoveAsync(peerId, cancellationToken);
        }
        finally
        {
            _storeUpdates.Release();
        }
    }

    private void MarkOffline(string peerId)
    {
        _online.Remove(peerId);
        if (_targets.TryGetValue(peerId, out var target))
        {
            Stop(target);
        }
    }

    private void Start(BridgeServer bridge, RelaySession relay, Target target)
    {
        var connection = new OnlineConnection();
        target.Connection = connection;
        var alias = target.Pair.Alias;
        foreach (var (retiredAlias, _) in _workers.Where(worker => worker.Value.IsCompletedSuccessfully).ToArray())
        {
            _workers.Remove(retiredAlias);
        }

        var previous = _workers.GetValueOrDefault(alias, Task.CompletedTask);
        _workers[alias] = RunOnlineAsync(bridge, relay, target, connection, previous);
    }

    private void Stop(Target target)
    {
        var connection = target.Connection;
        target.Connection = null;
        SignalCatalogChange();
        if (connection is not null)
        {
            SetPendingApprovals(target, connection, 0);
            connection.Stop.Cancel();
            connection.Transport?.Dispose();
            connection.Tunnel?.Disconnect();
        }
    }

    private async Task RunOnlineAsync(BridgeServer bridge, RelaySession relay, Target target,
        OnlineConnection online, Task previous)
    {
        var token = online.Stop.Token;
        var peer = target.Pair.Peer;
        var delay = InitialRetryDelay;
        try
        {
            await previous.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            while (true)
            {
                token.ThrowIfCancellationRequested();
                long? pausedSince;
                lock (_gate)
                {
                    pausedSince = online.LastPausedNotice;
                }

                if (pausedSince is { } lastNotice)
                {
                    // A call can wake the retry before the Host can send another notice.
                    var untilNextNotice = PausedNoticeInterval - Stopwatch.GetElapsedTime(lastNotice);
                    if (untilNextNotice > TimeSpan.Zero)
                    {
                        await Task.Delay(untilNextNotice, token);
                    }
                }

                uint number;
                do
                {
                    number = RelayTlsStream.NewSessionNumber();
                } while (!target.UsedSessionNumbers.Add(number));

                var attemptStarted = Stopwatch.GetTimestamp();
                using (var transport = new RelayTlsStream(relay, peer.DeviceId, number))
                {
                    lock (_gate)
                    {
                        token.ThrowIfCancellationRequested();
                        online.Transport = transport;
                        online.AttemptRefused = false;
                        if (online.RetryRequested.Task.IsCompleted)
                        {
                            delay = InitialRetryDelay;
                            online.RetryRequested = NewSignal();
                        }
                    }

                    using var handshake = CancellationTokenSource.CreateLinkedTokenSource(token);
                    if (pausedSince.HasValue)
                    {
                        handshake.CancelAfter(PausedRetryDelay);
                    }

                    try
                    {
                        await using var connection = await transport.ConnectAsync(certificate, peer.PublicKey, handshake.Token);
                        delay = InitialRetryDelay;
                        var tunnel = new TunnelPeer(connection);
                        lock (_gate)
                        {
                            token.ThrowIfCancellationRequested();
                            if (!online.AttemptRefused)
                            {
                                online.LastPausedNotice = null;
                                online.RetryRequested = NewSignal();
                            }
                            online.Tunnel = tunnel;
                        }

                        await ServeTunnelAsync(bridge, target, online, tunnel, token);
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested && handshake.IsCancellationRequested)
                    {
                        Console.Error.WriteLine($"Secure session with target '{target.Pair.Alias}' ended: The paused retry's TLS handshake exceeded 5 seconds.");
                    }
                    catch (Exception exception) when (exception is IOException or AuthenticationException or TimeoutException or FormatException)
                    {
                        if (!token.IsCancellationRequested)
                        {
                            Console.Error.WriteLine($"Secure session with target '{target.Pair.Alias}' ended: {exception.Message}");
                        }
                    }
                    finally
                    {
                        lock (_gate)
                        {
                            online.Transport = null;
                        }
                    }
                }

                Task retryRequested;
                TimeSpan retryIn;
                lock (_gate)
                {
                    retryRequested = online.RetryRequested.Task;
                    retryIn = online.LastPausedNotice is { } notice
                        ? PausedRetryDelay - Stopwatch.GetElapsedTime(Math.Max(notice, attemptStarted))
                        : delay;
                    delay = online.LastPausedNotice.HasValue
                        ? InitialRetryDelay
                        : TimeSpan.FromTicks(Math.Min(MaximumRetryDelay.Ticks, delay.Ticks * 2));
                }

                if (retryIn > TimeSpan.Zero)
                {
                    try
                    {
                        await retryRequested.WaitAsync(retryIn, token);
                    }
                    catch (TimeoutException)
                    {
                        // Retry on schedule unless a call wakes this target sooner.
                    }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The peer went offline, was removed, or its session needs to be restarted.
        }
        finally
        {
            lock (_gate)
            {
                if (target.Connection == online)
                {
                    target.Connection = null;
                    SignalCatalogChange();
                }

                online.Stop.Dispose();
            }
        }
    }

    private async Task ServeTunnelAsync(BridgeServer bridge, Target target, OnlineConnection online,
        TunnelPeer tunnel, CancellationToken cancellationToken)
    {
        var catalog = Task.CompletedTask;
        var retries = new List<Task>();
        ServerReopener? reopener = null;
        try
        {
            var chatSettingOn = bridge.OfferChatInstructions;
            List<string> features = [TunnelFeatures.Approvals, TunnelFeatures.LargeMessages];
            if (chatSettingOn)
            {
                features.Add(TunnelFeatures.Chat);
            }

            if (bridge.Images is not null)
            {
                features.Add(TunnelFeatures.Images);
            }

            await tunnel.SendHelloAsync(deviceName, [.. features], cancellationToken);
            var first = await tunnel.ReceiveAsync(cancellationToken);
            if (first is null)
            {
                return;
            }

            if (first is not TunnelMessage.Hello hello)
            {
                throw new IOException("The secure session did not start with a hello message.");
            }

            var usesChat = ChatNegotiation.BridgeUsesChat(chatSettingOn, hello.Features);
            lock (_gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                online.UsesChat = usesChat;
                var state = usesChat ? "on" : chatSettingOn ? "unavailable" : "off";
                writeChatLine?.Invoke($"TARGET {target.Pair.Alias} CHAT {state}");
            }

            var next = await tunnel.ReceiveAsync(cancellationToken);
            if (next is null)
            {
                return;
            }

            if (next is not TunnelMessage.Catalog(var servers))
            {
                throw new IOException("The Host did not send a server catalog after its hello.");
            }

            lock (_gate)
            {
                if (!IsCurrentSession(target, online, tunnel))
                {
                    return;
                }

                reopener = new ServerReopener(TimeProvider.System, ReopenServerAsync);
                online.Reopener = reopener;
            }

            catalog = ConnectCatalogAsync(bridge, target, online, tunnel, servers, cancellationToken);
            while (await tunnel.ReceiveAsync(cancellationToken) is { } message)
            {
                switch (message)
                {
                    case TunnelMessage.Chat(var entry) when usesChat:
                        lock (_gate)
                        {
                            // A stopped worker may still have read a frame from the preceding session.
                            if (target.Connection == online && !online.AttemptRefused)
                            {
                                var alias = target.Pair.Alias;
                                ChatLog.Upsert(alias, entry);
                                writeChatLine?.Invoke(FormatChatEntryLine(alias, entry));
                            }
                        }

                        break;
                    case TunnelMessage.Approvals(var pending):
                        lock (_gate)
                        {
                            if (target.Connection == online && !online.AttemptRefused)
                            {
                                SetPendingApprovals(target, online, pending);
                            }
                        }

                        break;
                    case TunnelMessage.Mcp mcp:
                        await tunnel.ReceiveMcpAsync(mcp, cancellationToken);
                        break;
                    case TunnelMessage.Close close:
                        tunnel.ReceiveClose(close);
                        break;
                    case TunnelMessage.Open(var streamId, _):
                        await tunnel.RejectStreamAsync(streamId, cancellationToken);
                        break;
                    default:
                        throw new IOException("Unexpected message in the secure Bridge session.");
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                online.Reopener = null;
                online.Tunnel = null;
                online.CatalogReady = false;
                online.UsesChat = null;
                SetPendingApprovals(target, online, 0);
                tunnel.Disconnect();
                SignalCatalogChange();
            }

            try
            {
                if (reopener is not null)
                {
                    await reopener.DisposeAsync();
                }
            }
            finally
            {
                // Once the reopener has stopped, no more serving tasks can be added.
                await Task.WhenAll(catalog, Task.WhenAll(retries));
            }
        }

        Task<bool> ReopenServerAsync(string server, CancellationToken stop)
        {
            lock (_gate)
            {
                if (!IsCurrentSession(target, online, tunnel))
                {
                    return Task.FromResult(false);
                }
            }

            var reopened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var serving = ConnectServerAsync(bridge, target, online, tunnel, server, stop, reopened: reopened);
            lock (_gate)
            {
                retries.RemoveAll(task => task.IsCompletedSuccessfully);
                retries.Add(serving);
            }

            return reopened.Task;
        }
    }

    private static bool IsCurrentSession(Target target, OnlineConnection online, TunnelPeer tunnel) =>
        target.Connection == online && online.Tunnel == tunnel && !online.AttemptRefused && !online.Stop.IsCancellationRequested;

    private static string FormatChatEntryLine(string alias, ChatEntry entry)
    {
        var wireNames = JsonNamingPolicy.SnakeCaseLower;
        var from = wireNames.ConvertName(entry.From.ToString());
        var kind = wireNames.ConvertName(entry.Kind.ToString());
        var state = wireNames.ConvertName(entry.State.ToString());
        return $"TARGET {alias} CHATENTRY {entry.Id} {from} {kind} {state}";
    }

    private void SetPendingApprovals(Target target, OnlineConnection online, int pending)
    {
        if (online.PendingApprovals != pending)
        {
            online.PendingApprovals = pending;
            approvalsChanged?.Invoke(target.Pair.Alias, pending);
        }
    }

    private async Task ConnectCatalogAsync(BridgeServer bridge, Target target, OnlineConnection online,
        TunnelPeer tunnel, IReadOnlyList<string> servers, CancellationToken cancellationToken)
    {
        var pending = servers.Count;
        if (pending == 0)
        {
            MarkCatalogReady(target, online);
            return;
        }

        await Task.WhenAll(servers.Select(server =>
            ConnectServerAsync(bridge, target, online, tunnel, server, cancellationToken, initialized: ServerInitialized)));
        return;

        void ServerInitialized()
        {
            if (Interlocked.Decrement(ref pending) == 0)
            {
                MarkCatalogReady(target, online);
            }
        }
    }

    private async Task ConnectServerAsync(
        BridgeServer bridge, Target target, OnlineConnection online, TunnelPeer tunnel, string server,
        CancellationToken cancellationToken, Action? initialized = null, TaskCompletionSource<bool>? reopened = null)
    {
        var alias = target.Pair.Alias;
        TunnelStream? stream = null;
        McpClient? client = null;
        var registered = false;
        try
        {
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                deadline.CancelAfter(ServerInitializationLimit);
                stream = await tunnel.OpenAsync(Interlocked.Increment(ref _nextStreamId), server, deadline.Token);
                using var setup = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, stream.Disconnected);
                client = await McpClient.CreateAsync(new StreamClientTransport(stream, stream),
                    bridge.CreateRemoteClientOptions(alias, server), cancellationToken: setup.Token);
                setup.Token.ThrowIfCancellationRequested();
                bridge.AddRemoteServer(alias, server, client, stream.Disconnected);
                registered = true;
                lock (_gate)
                {
                    SignalCatalogChange();
                    if (reopened is not null && IsCurrentSession(target, online, tunnel))
                    {
                        writeChatLine?.Invoke($"TARGET {alias} SERVER {server} up");
                    }
                }

                reopened?.TrySetResult(true);
            }
            finally
            {
                initialized?.Invoke();
            }

            await client.Completion.WaitAsync(stream.Disconnected);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested
            || stream?.Disconnected.IsCancellationRequested == true && (registered || reopened is null))
        {
            // The peer or application closed the stream.
        }
        catch (Exception exception) when (exception is IOException or McpException or OperationCanceledException)
        {
            Console.Error.WriteLine($"Could not serve '{server}' on target '{alias}': {exception.Message}");
        }
        finally
        {
            try
            {
                if (stream is not null)
                {
                    try
                    {
                        await tunnel.CloseAsync(stream, cancellationToken);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        // The peer or application closed the stream.
                    }
                    catch (IOException exception)
                    {
                        Console.Error.WriteLine($"Could not close '{server}' on target '{alias}': {exception.Message}");
                    }
                }

                if (registered)
                {
                    await bridge.RemoveRemoteServerAsync(alias, server, client!);
                }
                else if (client is not null)
                {
                    await client.DisposeAsync();
                }

                lock (_gate)
                {
                    if ((registered || reopened is null) && IsCurrentSession(target, online, tunnel))
                    {
                        online.Reopener?.Dropped(server);
                        if (registered)
                        {
                            writeChatLine?.Invoke($"TARGET {alias} SERVER {server} down");
                        }
                    }
                }
            }
            finally
            {
                // A failed try can finish only after its stream has been closed.
                reopened?.TrySetResult(false);
            }
        }
    }

    private async Task WaitForFirstCatalogAsync()
    {
        // Give the first discovery time to see a catalog. Later targets announce themselves through list changes.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            while (true)
            {
                Task changed;
                lock (_gate)
                {
                    if (_targets.Count == 0 || _targets.Values.Any(target => target.Connection is { CatalogReady: true }))
                    {
                        return;
                    }

                    changed = _catalogChanged.Task;
                }

                await changed.WaitAsync(deadline.Token);
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            // Serve the available tools when the catalog window expires.
        }
    }

    private void MarkCatalogReady(Target target, OnlineConnection online)
    {
        lock (_gate)
        {
            if (target.Connection == online && online.Tunnel is not null && !online.AttemptRefused)
            {
                online.CatalogReady = true;
                SignalCatalogChange();
            }
        }
    }

    private void SignalCatalogChange()
    {
        _catalogChanged.TrySetResult();
        _catalogChanged = NewSignal();
    }

    private static TaskCompletionSource NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class Target(PairedTarget pair)
    {
        public PairedTarget Pair { get; } = pair;
        public HashSet<uint> UsedSessionNumbers { get; } = [];
        public OnlineConnection? Connection { get; set; }
    }

    private sealed class OnlineConnection
    {
        public CancellationTokenSource Stop { get; } = new();
        public TaskCompletionSource RetryRequested { get; set; } = NewSignal();
        public RelayTlsStream? Transport { get; set; }
        public TunnelPeer? Tunnel { get; set; }
        public ServerReopener? Reopener { get; set; }
        public bool CatalogReady { get; set; }
        public bool? UsesChat { get; set; }
        public int PendingApprovals { get; set; }
        public bool AttemptRefused { get; set; }
        public long? LastPausedNotice { get; set; }
        public long PausedNoticeCount { get; set; }
    }
}
