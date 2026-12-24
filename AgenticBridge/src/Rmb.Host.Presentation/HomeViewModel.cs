using System.ComponentModel;
using System.Windows.Input;
using Rmb.Host.Core;

namespace Rmb.Host.Presentation;

public sealed class HomeViewModel : INotifyPropertyChanged
{
    private const string TerminalKind = "terminal";
    private readonly IHostEngine _engine;
    private readonly PresentationContext _context = new();
    private readonly ViewModelCommand _letSomeoneConnect;
    private Dictionary<(string Kind, string Id, string? AmbiguousName), ShareRowViewModel> _rowsByKey = [];
    private IReadOnlyList<ShareRowViewModel> _rows = [];
    private IReadOnlyList<AskingDeviceViewModel> _askingDevices = [];
    private HostSnapshot? _snapshot;
    private string _subtitle = string.Empty;
    private Func<bool, Task>? _setTerminalRequested;
    private bool _changingTerminal;
    private Func<bool, Task>? _setAiCanAddServersRequested;
    private bool _changingAiCanAddServers;
    private readonly ViewModelCommand _toggleAiCanAddServers;
    private readonly ViewModelCommand _stopRunWithoutAsking;

    public HomeViewModel(IHostEngine engine)
    {
        _engine = engine;
        _stopRunWithoutAsking = new ViewModelCommand(() => { engine.SetRunWithoutAsking(false); }, () => RunWithoutAsking);
        PauseOrResume = new ViewModelCommand(PauseOrResumeAsync);
        AddServer = new ViewModelCommand(() => EditServerRequested?.Invoke(null));
        _toggleAiCanAddServers = new ViewModelCommand(ToggleAiCanAddServersAsync, () => CanToggleAiCanAddServers);
        _letSomeoneConnect = new ViewModelCommand(
            () => engine.CreatePairingCodeAsync(CancellationToken.None), () => CanStartPairing);
        engine.Changed += OnEngineChanged;
        ApplySnapshot(engine.Current);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Asks the owner to confirm a sharing warning.</summary>
    public event Func<string, Task<bool>>? ConfirmShare;

    /// <summary>Asks the app to turn Terminal on or off; the argument is the wanted state.</summary>
    public event Func<bool, Task>? SetTerminalRequested
    {
        add
        {
            _setTerminalRequested += value;
            UpdateTerminalToggle();
        }
        remove
        {
            _setTerminalRequested -= value;
            UpdateTerminalToggle();
        }
    }

    public static string TerminalWarning =>
        "Terminal lets the AI ask to run commands with your rights on this PC. You approve each command before it runs.";

    /// <summary>Shown in the Add a server window (M3f-C1 §5.1).</summary>
    /// <summary>Shown in the Add a server window for a server at an address (M3f-C3 §5.1).</summary>
    public const string AddedAddressWarning =
        "This server runs on this PC with your rights. It can read and change your files and reach your local network. "
        + "Add only servers you trust. Changes it makes ask you first, as for other servers.";

    public const string AddedServerWarning =
        "This program will run with your rights. It can read and change your files and reach your local network. "
        + "Add only programs you trust. Changes it makes ask you first, as for other servers.";

    /// <summary>Confirmed before the owner lets the AI add servers (M3f-C1 §5.2).</summary>
    public const string AiServersWarning =
        "The AI will be able to ask to add programs that run with your rights on this PC. You approve each one.";

    /// <summary>Asks the app to open the Add a server window (null) or the Edit window for a server (M3f-C1 §5.2).</summary>
    public event Action<string?>? EditServerRequested;

    /// <summary>Asks the app to turn "Let the AI add servers" on or off (M3f-C1 §5.2).</summary>
    public event Func<bool, Task>? SetAiCanAddServersRequested
    {
        add
        {
            _setAiCanAddServersRequested += value;
            UpdateAiToggle();
        }
        remove
        {
            _setAiCanAddServersRequested -= value;
            UpdateAiToggle();
        }
    }

    public ICommand AddServer { get; }

    public bool AiCanAddServers => TerminalOn && _snapshot?.AiCanAddServers == true;

    public bool CanToggleAiCanAddServers => TerminalOn && _setAiCanAddServersRequested is not null
        && !_changingAiCanAddServers && !_changingTerminal;

    public static string RunWithoutAskingWarning =>
        "The AI can run any command as you, and add, change or remove its servers, without asking you. This turns off by itself when the AI disconnects.";

    /// <summary>To confirm before keeping it on (M3n-C1 §3.2).</summary>
    public static string UnattendedWarning =>
        "Anyone using a paired AI PC can run any command on this PC, at any time, without asking. This stays on after a disconnect and a restart. Use it only on a PC you could set up again from scratch.";

    public static string UnattendedHint => "Stays on after a disconnect and a restart, for the AI PCs paired now.";

    public bool RunWithoutAsking => _snapshot?.RunWithoutAsking == true;

    /// <summary>Paired devices that still ask while the mode is kept on (K2).</summary>
    public IReadOnlyList<AskingDeviceViewModel> AskingDevices => _askingDevices;

    /// <summary>Said next to Resume: resuming starts it again (K3).</summary>
    public string ResumeNote => _snapshot is { SharingPaused: true, Unattended: not null }
        ? "When you resume, commands run without asking again." : string.Empty;

    public ICommand StopRunWithoutAsking => _stopRunWithoutAsking;

    public string AiCanAddServersHint => TerminalOn
        ? RunWithoutAsking ? "It can add, change or remove servers without asking."
            : "It asks you before it adds, changes or removes one."
        : "Share Terminal first.";

    public ICommand ToggleAiCanAddServers => _toggleAiCanAddServers;

    private bool TerminalOn => _snapshot?.Shared.Any(item => item.Kind == TerminalKind && IsTerminalOn(item)) == true;

    public string Title => _snapshot switch
    {
        { SharingPaused: true, RelayOnline: true } => "Sharing is paused",
        { RelayOnline: true } => "Sharing is on",
        _ => "Not connected to the relay",
    };

    public string Subtitle => _subtitle;

    public bool ChatNameTaken => _snapshot?.ChatNameTaken == true;

    public string PauseOrResumeLabel => _snapshot?.SharingPaused == true ? "Resume sharing" : "Pause sharing";

    public ICommand PauseOrResume { get; }

    public ICommand LetSomeoneConnect => _letSomeoneConnect;

    public IReadOnlyList<ShareRowViewModel> Rows => _rows;

    private bool CanStartPairing => _snapshot is { RelayOnline: true, SharingPaused: false };

    private bool CanToggleTerminal => _setTerminalRequested is not null && !_changingTerminal;

    private Task PauseOrResumeAsync()
    {
        if (_engine.Current.SharingPaused)
        {
            _engine.Resume();
            return Task.CompletedTask;
        }

        return _engine.PauseAsync();
    }

    private void OnEngineChanged(HostSnapshot snapshot) => _context.Run(() => ApplySnapshot(snapshot));

    private void ApplySnapshot(HostSnapshot snapshot)
    {
        var previousTitle = Title;
        var previousSubtitle = Subtitle;
        var previousLabel = PauseOrResumeLabel;
        var couldStartPairing = CanStartPairing;
        var ranWithoutAsking = RunWithoutAsking;
        var chatNameWasTaken = ChatNameTaken;
        var previousResumeNote = ResumeNote;

        _snapshot = snapshot;
        _subtitle = snapshot.Sessions.Count switch
        {
            0 => "Nobody connected.",
            1 => $"Connected now: {TrayStates.DeviceNames(snapshot.Sessions)}. Everything it does is in Activity.",
            _ => $"Connected now: {TrayStates.DeviceNames(snapshot.Sessions)}. Everything they do is in Activity.",
        };

        UpdateRows(snapshot);
        UpdateAskingDevices(snapshot);
        UpdateAiToggle();
        if (RunWithoutAsking != ranWithoutAsking)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RunWithoutAsking)));
            _stopRunWithoutAsking.RaiseCanExecuteChanged();
        }
        NotifyIfChanged(Title != previousTitle, nameof(Title));
        NotifyIfChanged(Subtitle != previousSubtitle, nameof(Subtitle));
        NotifyIfChanged(ResumeNote != previousResumeNote, nameof(ResumeNote));
        NotifyIfChanged(PauseOrResumeLabel != previousLabel, nameof(PauseOrResumeLabel));
        NotifyIfChanged(ChatNameTaken != chatNameWasTaken, nameof(ChatNameTaken));
        if (CanStartPairing != couldStartPairing)
        {
            _letSomeoneConnect.RaiseCanExecuteChanged();
        }
    }

    private void UpdateRows(HostSnapshot snapshot)
    {
        const string discoveredKind = "discovered";
        var rowsByKey = new Dictionary<(string Kind, string Id, string? AmbiguousName), ShareRowViewModel>();
        var rows = new List<ShareRowViewModel>();
        var unavailable = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in snapshot.Shared)
        {
            var isTerminal = item.Kind == TerminalKind;
            var key = (item.Kind, item.Name, (string?)null);
            if (!_rowsByKey.TryGetValue(key, out var row))
            {
                row = new ShareRowViewModel(item.Name, item.Kind, isTerminal ? ToggleTerminalAsync : null);
            }

            var state = StateText(item.Description, item.NotAvailableReason);
            if (item.Kind == "added")
            {
                state = item.Origin == "ai" ? $"Added by AI · {item.AddedBy} · {state}" : $"Added by you · {state}";
                row.Edit ??= new ViewModelCommand(() => EditServerRequested?.Invoke(row.Name));
            }

            state += NoAskText(snapshot, item.Name);
            row.Update(item.Name, state, string.Empty,
                canToggle: isTerminal && CanToggleTerminal, isShared: !isTerminal || IsTerminalOn(item));
            if (item.Kind == "configured" && item.NotAvailableReason is { } reason)
            {
                unavailable.Add(item.Name, reason);
            }

            rowsByKey.Add(key, row);
            rows.Add(row);
        }

        var discoveryCounts = snapshot.Discovered.CountBy(item => item.Id).ToDictionary();
        foreach (var item in snapshot.Discovered)
        {
            // Ambiguous IDs can be listed but cannot identify the target of a toggle.
            var ambiguous = discoveryCounts[item.Id] > 1;
            var key = (discoveredKind, item.Id, ambiguous ? item.Name : null);
            if (!_rowsByKey.TryGetValue(key, out var row))
            {
                row = new ShareRowViewModel(item.Name, discoveredKind, () => ToggleDiscoveredAsync(item.Id));
            }

            var sources = item.Sources.Count == 0 ? string.Empty : $"From {string.Join(", ", item.Sources)}";
            var reason = item.NotShareableReason ?? (item.Shared ? unavailable.GetValueOrDefault(item.Name) : null);
            var state = StateText(item.Shared ? "shared" : "not shared", reason);
            if (item.Shared)
            {
                state += NoAskText(snapshot, item.Name);
            }

            row.Update(item.Name, state, sources, !ambiguous && (item.Shared || item.NotShareableReason is null), item.Shared);
            rowsByKey.Add(key, row);
            rows.Add(row);
        }

        foreach (var (key, row) in _rowsByKey)
        {
            if (key.Kind is discoveredKind or TerminalKind && !rowsByKey.ContainsKey(key))
            {
                row.SetCanToggle(false);
            }
        }

        _rowsByKey = rowsByKey;
        if (!_rows.SequenceEqual(rows))
        {
            _rows = rows.AsReadOnly();
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Rows)));
        }
    }

    private static string NoAskText(HostSnapshot snapshot, string name) =>
        snapshot.Unattended?.Servers.Contains(name, StringComparer.Ordinal) == true
            ? name == "files" ? " · changes run without asking" : " · runs without asking"
            : snapshot.AlwaysAllowed.Contains(name, StringComparer.Ordinal) ? " · runs without asking (set in the settings file)" : string.Empty;

    private void UpdateAskingDevices(HostSnapshot snapshot)
    {
        var asking = snapshot.Unattended is { } mode
            ? snapshot.PairedDevices.Where(device => !mode.Devices.Contains(device.DeviceId, StringComparer.Ordinal)).ToArray() : [];
        if (!_askingDevices.Select(item => item.DeviceId).SequenceEqual(asking.Select(device => device.DeviceId)))
        {
            _askingDevices = Array.AsReadOnly(asking.Select(device => new AskingDeviceViewModel(device.DeviceId, device.Name,
                new ViewModelCommand(() => IncludeDeviceAsync(device.DeviceId)))).ToArray());
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AskingDevices)));
        }
    }

    private async Task IncludeDeviceAsync(string deviceId)
    {
        if (await ConfirmSharingAsync(UnattendedWarning))
        {
            _engine.IncludeUnattended(deviceId);
        }
    }

    private void UpdateTerminalToggle()
    {
        UpdateAiToggle();
        foreach (var row in _rows.Where(row => row.Kind == TerminalKind))
        {
            row.SetCanToggle(CanToggleTerminal);
        }
    }

    private void UpdateAiToggle()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AiCanAddServers)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanToggleAiCanAddServers)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AiCanAddServersHint)));
        _toggleAiCanAddServers.RaiseCanExecuteChanged();
    }

    private async Task ToggleAiCanAddServersAsync()
    {
        if (!CanToggleAiCanAddServers)
        {
            return;
        }

        var enabled = !AiCanAddServers;
        _changingAiCanAddServers = true;
        UpdateAiToggle();
        try
        {
            if (enabled && !await ConfirmSharingAsync(AiServersWarning))
            {
                return;
            }

            if (TerminalOn && _setAiCanAddServersRequested is { } request)
            {
                foreach (Func<bool, Task> handler in request.GetInvocationList())
                {
                    await handler(enabled);
                }
            }
        }
        finally
        {
            _changingAiCanAddServers = false;
            UpdateAiToggle();
        }
    }

    private async Task ToggleTerminalAsync()
    {
        var terminal = _engine.Current.Shared.FirstOrDefault(item => item.Kind == TerminalKind);
        if (terminal is null || !CanToggleTerminal)
        {
            return;
        }

        var enable = !IsTerminalOn(terminal);
        _changingTerminal = true;
        try
        {
            UpdateTerminalToggle();
            if (enable && !await ConfirmSharingAsync(TerminalWarning))
            {
                return;
            }

            if (_setTerminalRequested is { } request)
            {
                foreach (Func<bool, Task> handler in request.GetInvocationList())
                {
                    await handler(enable);
                }
            }
        }
        finally
        {
            _changingTerminal = false;
            UpdateTerminalToggle();
        }
    }

    private static bool IsTerminalOn(SharedItem item) => !item.Description.StartsWith("Off", StringComparison.Ordinal);

    private async Task ToggleDiscoveredAsync(string id)
    {
        var item = FindDiscovered(id);
        if (item is null)
        {
            return;
        }

        if (item.Shared)
        {
            _engine.Unshare(id);
            return;
        }

        if (item.NotShareableReason is not null
            || !await ConfirmSharingAsync($"{item.Name} runs with your rights and can reach your local network."))
        {
            return;
        }

        if (FindDiscovered(id) is { Shared: false, NotShareableReason: null } current && current.Name == item.Name)
        {
            _engine.Share(id);
        }
    }

    private async Task<bool> ConfirmSharingAsync(string warning)
    {
        if (ConfirmShare is not { } confirm)
        {
            return false;
        }

        foreach (Func<string, Task<bool>> handler in confirm.GetInvocationList())
        {
            if (!await handler(warning))
            {
                return false;
            }
        }

        return true;
    }

    private DiscoveredItem? FindDiscovered(string id)
    {
        var matches = _engine.Current.Discovered.Where(item => item.Id == id).Take(2).ToArray();
        return matches is [var found] ? found : null;
    }

    private static string StateText(string description, string? reason) =>
        reason is null ? description : $"Not available: {reason}";

    private void NotifyIfChanged(bool changed, string propertyName)
    {
        if (changed)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
