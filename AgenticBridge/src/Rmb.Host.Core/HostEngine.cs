using System.Diagnostics;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Data.Sqlite;
using Rmb.Host.Control;
using Rmb.Host.Discovery;
using Rmb.Host.Files;
using Rmb.Host.Servers;
using Rmb.Host.Terminal;
using Rmb.RelayClient;
using Rmb.Tunnel;
using RelayLink = Rmb.RelayClient.RelayClient;

namespace Rmb.Host.Core;

/// <summary>Runs the Host independently of the owner's console or windows.</summary>
public sealed partial class HostEngine(HostSettings settings, IHostPrompts prompts, TimeProvider clock) : IHostEngine, IAsyncDisposable
{
    private readonly Lock _lifecycle = new();
    private readonly Lock _discoveryGate = new();
    private readonly Lock _snapshotGate = new();
    private readonly CancellationTokenSource _stopping = new();
    private readonly Queue<Action> _notifications = [];
    private readonly Dictionary<string, (ConnectedDevice Device, int Count)> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, OwnerChat> _chats = new(StringComparer.Ordinal);
    private readonly Dictionary<ConfiguredServer, string> _unavailable = new(ReferenceEqualityComparer.Instance);

    private HostSnapshot _current = new(false, false, [], null, [], [], 0, false, []);
    private bool _publishing;
    private HostCatalog? _catalog;
    private IReadOnlyList<DiscoveryStatus> _discoveryStatus = [];
    private ITimer? _codeExpiry;
    private long _offerVersion;
    private Task? _start;
    private Task? _dispose;
    private RelayLink? _relay;
    private HostDiscovery? _discovery;
    private HostSharing? _sharing;
    private HostPairing? _pairing;
    private DeviceIdentity? _identity;
    private X509Certificate2? _certificate;
    private ActivityLog? _activity;
    private ApprovalRuleStore? _approvalRules;
    private ConfiguredServerSupervisor? _configuredServers;
    private Task? _retention;

    /// <summary>Shrinks large images for the AI to look at; null when this Host can't (M3n-C1 §5.3).</summary>
    public IImagePreparer? ImagePreparer { get; init; }

    public HostSnapshot Current => Volatile.Read(ref _current);

    /// <summary>Delivers snapshots in order on a background thread.</summary>
    public event Action<HostSnapshot>? Changed;
    public event Action<ConnectedDevice, ChatEntry>? ChatChanged;

    public event Action<string>? Output;
    public event Action<string>? Error;

    internal bool RelayConnected => GetStarted(_relay).WaitUntilConnectedAsync(CancellationToken.None).IsCompletedSuccessfully;
    internal Task PairingAnswer => GetStarted(_pairing).PairingAnswer;

    /// <summary>Initializes local state and starts the relay connection and its reconnect loop.</summary>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        lock (_lifecycle)
        {
            ObjectDisposedException.ThrowIf(_dispose is not null, this);
            return _start ??= Task.Run(() => StartCoreAsync(cancellationToken));
        }
    }

    internal Task WaitUntilConnectedAsync(CancellationToken cancellationToken) =>
        GetStarted(_relay).WaitUntilConnectedAsync(cancellationToken);

    public async Task<PairingCode> CreatePairingCodeAsync(CancellationToken cancellationToken)
    {
        var relay = await GetStarted(_relay).WaitUntilConnectedAsync(cancellationToken).ConfigureAwait(false);
        var offerVersion = Volatile.Read(ref _offerVersion);
        var code = await relay.CreatePairingCodeAsync(cancellationToken).ConfigureAwait(false);
        UpdateSnapshot(snapshot =>
        {
            if (_codeExpiry is null || offerVersion != _offerVersion)
            {
                return snapshot;
            }

            var remaining = code.ExpiresAt - clock.GetUtcNow();
            _codeExpiry.Change(remaining > TimeSpan.Zero ? remaining : Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            return snapshot with { Code = remaining > TimeSpan.Zero ? code : null };
        });
        return code;
    }

    public Task PauseAsync()
    {
        SetSessionNoAsk(false, "paused");
        return GetStarted(_sharing).PauseAsync();
    }

    public void Resume() => GetStarted(_sharing).Resume();

    public Task RemoveDeviceAsync(string deviceId) => RemoveDeviceAsync(deviceId, _stopping.Token);

    public void RemoveRule(string id) => TryRemoveRule(id);

    internal bool TryRemoveRule(string id) => GetStarted(_approvalRules).Remove(id);

    internal async Task RemoveDeviceAsync(string deviceId, CancellationToken cancellationToken)
    {
        if (deviceId is null || deviceId.Length != 32 || !deviceId.All(Uri.IsHexDigit))
        {
            throw new ArgumentException("Expected a 32-character hexadecimal device ID.");
        }

        var normalizedId = deviceId.ToLowerInvariant();
        var relay = await GetStarted(_relay).WaitUntilConnectedAsync(cancellationToken).ConfigureAwait(false);
        await GetStarted(_pairing).RemoveAsync(relay, normalizedId, cancellationToken).ConfigureAwait(false);
        GetStarted(_approvalRules).RemoveDevice(normalizedId);
    }

    public DiscoveryResult Scan()
    {
        lock (_discoveryGate)
        {
            var discovery = GetStarted(_discovery);
            var result = discovery.Scan(GetStarted(_activity));
            var status = discovery.Describe();
            UpdateSnapshot(snapshot =>
            {
                _discoveryStatus = status;
                return DescribeCatalog(snapshot, GetStarted(_catalog));
            });
            return result;
        }
    }

    public void Share(string id) => _ = ReportCatalogCloseAsync(ShareAndWaitAsync(id));

    public void Unshare(string id) => _ = ReportCatalogCloseAsync(UnshareAndWaitAsync(id));

    internal Task ShareAndWaitAsync(string id) => ChangeDiscoverySharing(id, share: true);

    internal Task UnshareAndWaitAsync(string id) => ChangeDiscoverySharing(id, share: false);

    public int ExportActivity(string path)
    {
        var activity = GetStarted(_activity);
        using var writer = new StreamWriter(path);
        return activity.ExportCsv(writer);
    }

    public IReadOnlyList<ActivityEntry> ReadActivity() => GetStarted(_activity).ReadAll();

    public IReadOnlyList<ChatEntry> ReadChat(string deviceId)
    {
        lock (_snapshotGate)
        {
            return !IsPaired(deviceId) ? [] : GetStarted(_activity).ReadChat(deviceId).Select(record =>
                new ChatEntry(record.Id, record.Time, ChatWireNames.ParseFrom(record.From), ChatWireNames.ParseKind(record.Kind),
                    record.Text, ChatWireNames.ParseState(record.State))
                {
                    Choices = record.Choices,
                    QuestionId = record.QuestionId,
                }).ToArray();
        }
    }

    public ChatSendResult SendChat(string deviceId, string text) => WriteChat(deviceId, chat => chat.Send(text));

    public ChatSendResult AnswerChat(string deviceId, string questionId, string text) =>
        WriteChat(deviceId, chat => chat.Answer(questionId, text));

    private ChatSendResult WriteChat(string deviceId, Func<OwnerChat, ChatEntry> send)
    {
        OwnerChat? chat;
        lock (_snapshotGate)
        {
            chat = IsPaired(deviceId) ? _chats.GetValueOrDefault(deviceId) : null;
        }

        if (chat is null)
        {
            return new ChatSendResult(false, "Chat isn't on for this device.");
        }

        try
        {
            return new ChatSendResult(true, null, send(chat).Id);
        }
        catch (ChatRefusedException refusal)
        {
            return new ChatSendResult(false, refusal.Message);
        }
    }

    private bool IsPaired(string deviceId) => _current.PairedDevices.Any(device => device.DeviceId == deviceId);

    internal void SetSessionChat(OwnerChat chat, bool active) => UpdateSnapshot(snapshot =>
    {
        if (active)
        {
            _chats[chat.DeviceId] = chat;
        }
        else if (_chats.GetValueOrDefault(chat.DeviceId) == chat)
        {
            _chats.Remove(chat.DeviceId);
        }

        var ids = _chats.Keys.Where(IsPaired).ToArray();
        if (!snapshot.ChatDevices.SequenceEqual(ids))
        {
            snapshot = snapshot with { ChatDevices = Array.AsReadOnly(ids) };
        }

        return WithChatWaits(snapshot);
    });

    internal void RefreshChatWaits() => UpdateSnapshot(WithChatWaits);

    private HostSnapshot WithChatWaits(HostSnapshot snapshot)
    {
        List<ChatWait> waits = [];
        foreach (var device in snapshot.Sessions)
        {
            if (snapshot.ChatDevices.Contains(device.DeviceId, StringComparer.Ordinal)
                && _chats.GetValueOrDefault(device.DeviceId)?.WaitingUntil is { } until)
            {
                waits.Add(new ChatWait(device.DeviceId, until));
            }
        }

        return snapshot.ChatWaits.Count == waits.Count && snapshot.ChatWaits.Zip(waits).All(pair =>
            pair.First.DeviceId == pair.Second.DeviceId && pair.First.Until.EqualsExact(pair.Second.Until))
            ? snapshot : snapshot with { ChatWaits = waits.AsReadOnly() };
    }

    internal void RecordChat(ConnectedDevice device, ChatEntry entry)
    {
        GetStarted(_activity).RecordChat(new ChatRecord(entry.Id, entry.Time, device.DeviceId, device.Name,
            ChatWireNames.Format(entry.From), ChatWireNames.Format(entry.Kind), entry.Text,
            ChatWireNames.Format(entry.State), entry.Choices, entry.QuestionId));
    }

    internal void NotifyChatChanged(ConnectedDevice device, ChatEntry entry)
    {
        lock (_snapshotGate)
        {
            if (ChatChanged is { } changed)
            {
                foreach (var subscriber in changed.GetInvocationList().Cast<Action<ConnectedDevice, ChatEntry>>())
                {
                    QueueNotification(() => subscriber(device, entry));
                }
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_lifecycle)
        {
            return new ValueTask(_dispose ??= Task.Run(DisposeCoreAsync));
        }
    }

    private async Task StartCoreAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateSettings();
        try
        {
            var rules = new ApprovalRuleStore(Path.Combine(settings.DataDirectory, "approval-rules.json"), clock);
            _approvalRules = rules;
            rules.Changed += RefreshRules;
            var folders = new SharedFolders(settings.SharedFolders);
            _addedStore = new AddedServerStore(settings.DataDirectory);
            _addedServers = _addedStore.Read();
            var discovery = new HostDiscovery(settings, folders, Write, _addedServers);
            HostCatalog catalog;
            try
            {
                catalog = discovery.Restore();
            }
            catch (ArgumentException exception) when (_addedServers.Length != 0)
            {
                throw new InvalidDataException($"Invalid catalog including '{Path.Combine(settings.DataDirectory, "added-servers.json")}'.", exception);
            }
            var unattended = OpenUnattended();
            _identity = DeviceIdentity.LoadOrCreate(settings.DataDirectory);
            _certificate = _identity.CreateCertificate();
            _activity = new ActivityLog(Path.Combine(settings.DataDirectory, "activity.db"), clock,
                TimeSpan.FromDays(settings.ActivityRetentionDays));
            _activity.AddSecrets(catalog.SecretValues().Concat(discovery.SecretValues()).Distinct(StringComparer.Ordinal));
            _activity.DeleteExpired();
            _pairing = new HostPairing(settings, _identity.PublicKey, prompts, clock,
                open => UpdateSnapshot(snapshot => snapshot with { PairingRequestOpen = open }),
                paired =>
                {
                    UpdateSnapshot(snapshot => WithChatWaits(snapshot with
                    {
                        PairedDevices = paired,
                        ChatDevices = Array.AsReadOnly(_chats.Keys.Where(id => paired.Any(device => device.DeviceId == id)).ToArray()),
                    }));
                    KeepOnlyPairedUnattended(paired);
                }, Write, Report);
            KeepOnlyPairedUnattended(_pairing.PairedDevices);
            _configuredServers = new ConfiguredServerSupervisor(Write);
            var approvalPrompt = new HostApprovalPrompt(prompts,
                delta => UpdateSnapshot(snapshot => snapshot with { PendingApprovals = snapshot.PendingApprovals + delta }),
                new TerminalGrantScopes(), rules, settings.DefaultTerminalDirectory(), () => _sessionNoAsk, unattended);
            _sharing = new HostSharing(settings, catalog, _certificate, _pairing, approvalPrompt, _activity, clock, _configuredServers,
                paused => UpdateSnapshot(snapshot => snapshot with { SharingPaused = paused }), SessionChanged,
                AvailabilityChanged, Write, Report, this);
            _discovery = discovery;
            _codeExpiry = clock.CreateTimer(_ => ExpireCode(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            cancellationToken.ThrowIfCancellationRequested();
            _stopping.Token.ThrowIfCancellationRequested();
            var paused = _sharing.IsPaused;
            var status = discovery.Describe();
            UpdateSnapshot(snapshot =>
            {
                _catalog = catalog;
                _discoveryStatus = status;
                return DescribeCatalog(snapshot with
                {
                    SharingPaused = paused,
                    Rules = rules.List(),
                    PairedDevices = _pairing.PairedDevices,
                }, catalog);
            });
            WriteUnattended();
            _retention = DeleteExpiredDailyAsync(_activity, _stopping.Token);
            _relay = RelayLink.Start(settings.RelayUrl, _identity, settings.DeviceName, OnRelayEventAsync, Report);
        }
        catch
        {
            await StopRuntimeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private void ValidateSettings()
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(prompts);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.DataDirectory);
        ArgumentNullException.ThrowIfNull(settings.RelayUrl);
        ArgumentNullException.ThrowIfNull(settings.SharedFolders);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(settings.ConsentTimeoutSeconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(settings.ApprovalTimeoutSeconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(settings.IdleTimeoutSeconds);
        ArgumentOutOfRangeException.ThrowIfNegative(settings.TerminalOutputLimitBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(settings.TerminalTimeoutSeconds);
    }

    private async ValueTask OnRelayEventAsync(RelaySession session, RelayEvent relayEvent, CancellationToken cancellationToken)
    {
        switch (relayEvent)
        {
            case RelayEvent.Connected:
                UpdateSnapshot(snapshot => snapshot with { RelayOnline = true });
                break;
            case RelayEvent.Disconnected:
                UpdateSnapshot(snapshot => snapshot with { RelayOnline = false });
                break;
            case RelayEvent.PairOffered:
                UpdateSnapshot(snapshot =>
                {
                    // The offer carries no code, so the one on screen may have been consumed.
                    _offerVersion++;
                    return snapshot with { Code = null };
                });
                break;
        }

        GetStarted(_sharing).OnRelayEvent(session, relayEvent);
        var pairing = GetStarted(_pairing);
        if (relayEvent is RelayEvent.PairRevoked(var peerId))
        {
            try
            {
                // Sharing has stopped this peer's session before we discard its lasting approvals.
                GetStarted(_approvalRules).RemoveDevice(peerId);
            }
            finally
            {
                await pairing.OnRelayEventAsync(session, relayEvent, cancellationToken).ConfigureAwait(false);
            }

            return;
        }

        await pairing.OnRelayEventAsync(session, relayEvent, cancellationToken).ConfigureAwait(false);
    }

    private void RefreshRules() => UpdateSnapshot(snapshot =>
    {
        if (_approvalRules is not { } store)
        {
            return snapshot;
        }

        var rules = store.List();
        return snapshot.Rules.SequenceEqual(rules) ? snapshot : snapshot with { Rules = rules };
    });

    private Task ChangeDiscoverySharing(string id, bool share)
    {
        lock (_discoveryGate)
        {
            var discovery = GetStarted(_discovery);
            var catalog = share ? discovery.Share(id) : discovery.Unshare(id);
            if (catalog is null)
            {
                return Task.CompletedTask;
            }

            var status = discovery.Describe();
            UpdateSnapshot(snapshot =>
            {
                _catalog = catalog;
                _discoveryStatus = status;
                foreach (var server in _unavailable.Keys.ToArray())
                {
                    if (!ReferenceEquals(catalog.GetConfiguredServer(server.Name), server))
                    {
                        _unavailable.Remove(server);
                    }
                }

                return DescribeCatalog(snapshot, catalog);
            });
            if (!share)
            {
                KeepOnlySharedUnattended(catalog);
            }

            return ReplaceCatalogWhenReady();
        }
    }

    private async Task ReportCatalogCloseAsync(Task closing)
    {
        try
        {
            await closing.ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Report($"Could not close the sessions using the previous catalog: {exception.GetType().Name}");
        }
    }

    private HostSnapshot DescribeCatalog(HostSnapshot snapshot, HostCatalog catalog)
    {
        var activeDiscovery = _discoveryStatus.Select(status => status.ActiveServer).OfType<ConfiguredServer>();
        var shared = WithNoAskState(catalog.Describe(_unavailable, activeDiscovery));
        var discovered = _discoveryStatus.Select(status =>
            status.ActiveServer is { } active && _unavailable.TryGetValue(active, out var unavailable)
                ? status.Item with { NotShareableReason = status.Item.NotShareableReason ?? unavailable }
                : status.Item).ToArray();
        var alwaysAllowed = catalog.Names.Where(name => catalog.GetPolicy(name) == ServerPolicy.AlwaysAllow).ToArray();
        return snapshot with
        {
            RunWithoutAsking = _sessionNoAsk || Unattended is not null,
            Unattended = Unattended,
            AlwaysAllowed = snapshot.AlwaysAllowed.SequenceEqual(alwaysAllowed) ? snapshot.AlwaysAllowed : Array.AsReadOnly(alwaysAllowed),
            AiCanAddServers = settings.TerminalEnabled && settings.AiCanAddServers,
            ChatNameTaken = catalog.Names.Contains(ChatServer.Name, StringComparer.Ordinal),
            Shared = snapshot.Shared.SequenceEqual(shared) ? snapshot.Shared : shared,
            Discovered = SameDiscovery(snapshot.Discovered, discovered) ? snapshot.Discovered : Array.AsReadOnly(discovered),
        };
    }

    private static bool SameDiscovery(IReadOnlyList<DiscoveredItem> current, IReadOnlyList<DiscoveredItem> updated) =>
        current.Count == updated.Count && current.Zip(updated).All(pair =>
            pair.First.Id == pair.Second.Id && pair.First.Name == pair.Second.Name && pair.First.Shared == pair.Second.Shared
            && pair.First.NotShareableReason == pair.Second.NotShareableReason && pair.First.Sources.SequenceEqual(pair.Second.Sources));

    private void SessionChanged(ConnectedDevice device, bool opened, string? reason)
    {
        lock (_snapshotGate)
        {
            if (!opened && reason != "catalog")
            {
                SetSessionNoAsk(false, "session_closed");
            }

            UpdateSnapshot(snapshot => UpdateSessions(snapshot, device, opened));
        }
    }

    private HostSnapshot UpdateSessions(HostSnapshot snapshot, ConnectedDevice device, bool opened)
    {
        var previous = _sessions.GetValueOrDefault(device.DeviceId);
        var count = previous.Count + (opened ? 1 : -1);
        if (count > 0)
        {
            _sessions[device.DeviceId] = (opened ? device : previous.Device, count);
        }
        else
        {
            _sessions.Remove(device.DeviceId);
        }

        var devices = _sessions.Values.Select(session => session.Device).ToArray();
        return snapshot.Sessions.SequenceEqual(devices)
            ? snapshot : WithChatWaits(snapshot with { Sessions = Array.AsReadOnly(devices) });
    }

    private void AvailabilityChanged(ConfiguredServer server, string? reason) => UpdateSnapshot(snapshot =>
    {
        if (_catalog is not { } catalog || !ReferenceEquals(catalog.GetConfiguredServer(server.Name), server)
            || _unavailable.GetValueOrDefault(server) == reason)
        {
            return snapshot;
        }

        if (reason is null)
        {
            _unavailable.Remove(server);
        }
        else
        {
            _unavailable[server] = reason;
        }

        return DescribeCatalog(snapshot, catalog);
    });

    private void ExpireCode() => UpdateSnapshot(snapshot =>
    {
        if (snapshot.Code is not { } code || _codeExpiry is null)
        {
            return snapshot;
        }

        var remaining = code.ExpiresAt - clock.GetUtcNow();
        if (remaining > TimeSpan.Zero)
        {
            _codeExpiry.Change(remaining, Timeout.InfiniteTimeSpan);
            return snapshot;
        }

        return snapshot with { Code = null };
    });

    private void UpdateSnapshot(Func<HostSnapshot, HostSnapshot> update)
    {
        lock (_snapshotGate)
        {
            var snapshot = update(_current);
            if (snapshot == _current)
            {
                return;
            }

            Volatile.Write(ref _current, snapshot);
            if (Changed is not { } changed)
            {
                return;
            }

            foreach (var subscriber in changed.GetInvocationList().Cast<Action<HostSnapshot>>())
            {
                QueueNotification(() => subscriber(snapshot));
            }
        }
    }

    private void QueueNotification(Action notify)
    {
        _notifications.Enqueue(notify);
        if (!_publishing)
        {
            _publishing = true;
            ThreadPool.UnsafeQueueUserWorkItem(_ => PublishChanges(), null);
        }
    }

    private void PublishChanges()
    {
        while (true)
        {
            Action notification;
            lock (_snapshotGate)
            {
                if (!_notifications.TryDequeue(out notification!))
                {
                    _publishing = false;
                    return;
                }
            }

            try
            {
                notification();
            }
            catch (Exception exception)
            {
                Report($"Could not deliver a Host update: {exception.GetType().Name}");
            }
        }
    }

    private async Task DeleteExpiredDailyAsync(ActivityLog activity, CancellationToken cancellationToken)
    {
        using var daily = new PeriodicTimer(TimeSpan.FromDays(1), clock);
        try
        {
            while (await daily.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    activity.DeleteExpired();
                }
                catch (SqliteException exception)
                {
                    Report($"Could not delete expired activity entries: {exception.Message}");
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The Host is stopping.
        }
    }

    private async Task DisposeCoreAsync()
    {
        try
        {
            _stopping.Cancel();
            if (_start is { } startup)
            {
                // StartAsync owns initialization failures and cleans up its partial state.
                await Task.WhenAny(startup).ConfigureAwait(false);
            }

            await StopRuntimeAsync().ConfigureAwait(false);
        }
        finally
        {
            _stopping.Dispose();
        }
    }

    private async Task StopRuntimeAsync()
    {
        try
        {
            if (_relay is { } relay)
            {
                _relay = null;
                await relay.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _stopping.Cancel();
            try
            {
                await Task.WhenAll(_sharing?.WaitForSessionsAsync() ?? Task.CompletedTask,
                    _pairing?.WaitForConsentsAsync() ?? Task.CompletedTask, _retention ?? Task.CompletedTask).ConfigureAwait(false);
                var flushed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (_snapshotGate)
                {
                    QueueNotification(flushed.SetResult);
                }

                await flushed.Task.ConfigureAwait(false);
            }
            finally
            {
                UpdateSnapshot(snapshot =>
                {
                    _codeExpiry?.Dispose();
                    _codeExpiry = null;
                    return snapshot with { Code = null, RelayOnline = false };
                });
                _configuredServers?.Dispose();
                _activity?.Dispose();
                if (_approvalRules is { } rules)
                {
                    rules.Changed -= RefreshRules;
                    _approvalRules = null;
                }

                if (_unattended is { } unattended)
                {
                    unattended.Changed -= RefreshUnattended;
                    _unattended = null;
                }

                _certificate?.Dispose();
                _identity?.Dispose();
                _sharing = null;
                _pairing = null;
                _retention = null;
                _configuredServers = null;
                _activity = null;
                _certificate = null;
                _identity = null;
                _discovery = null;
            }
        }
    }

    private T GetStarted<T>(T? component) where T : class =>
        component ?? throw new InvalidOperationException("The Host engine has not started.");

    private void Write(string message) => Output?.Invoke(message);

    private void Report(string message)
    {
        if (Error is { } report)
        {
            report(message);
        }
        else
        {
            Trace.TraceError(message);
        }
    }
}
