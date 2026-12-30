using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Rmb.ChatText;
using Rmb.Host.App.Views;
using Rmb.Host.Core;
using Rmb.Host.Presentation;
using Rmb.RelayClient;
using Rmb.Tunnel;

namespace Rmb.Host.App;

internal sealed class HostSession : IAsyncDisposable
{
    private readonly HostSettings _settings;
    private readonly UiStateFile _uiState;
    private readonly RollingLog _log;
    private readonly Dispatcher _dispatcher;
    private readonly Action<Window> _applyTheme;
    private readonly Func<bool, Task> _setTerminal;
    private readonly Func<bool, Task> _setAiCanAddServers;
    private readonly Action<MainWindow> _configureMainWindow;
    private readonly Action _cancelUpdateCheck;
    private readonly HostEngine _engine;
    private readonly PairingViewModel _pairing = new(TimeProvider.System);
    private readonly Dictionary<string, long> _pendingRemovals = new(StringComparer.Ordinal);
    private HomeViewModel? _home;
    private ActivityViewModel? _activity;
    private ChatViewModel? _chat;
    private bool _refreshingChat;
    private long _activityRefreshVersion;
    private MainWindow? _main;
    private BannerWindow? _banner;
    private BannerViewModel? _bannerViewModel;
    private PairingCodeWindow? _codeWindow;
    private AddServerWindow? _serverWindow;
    private PairingCode? _code;
    private string? _removalStatus;
    private bool _stopping;
    private bool _ready;

    internal HostSession(HostSettings settings, UiStateFile uiState, Dispatcher dispatcher, Action<Window> applyTheme, RollingLog log,
        Func<bool, Task> setTerminal, Func<bool, Task> setAiCanAddServers,
        Action<MainWindow> configureMainWindow, Action cancelUpdateCheck)
    {
        _settings = settings;
        _uiState = uiState;
        _log = log;
        _dispatcher = dispatcher;
        _applyTheme = applyTheme;
        _setTerminal = setTerminal;
        _setAiCanAddServers = setAiCanAddServers;
        _configureMainWindow = configureMainWindow;
        _cancelUpdateCheck = cancelUpdateCheck;
        _engine = new HostEngine(settings, new DesktopPrompts(dispatcher, settings, TimeProvider.System, applyTheme, cancelUpdateCheck), TimeProvider.System)
        {
            ImagePreparer = new WpfImagePreparer(),
        };
        _engine.Output += log.Write;
        _engine.Error += log.Write;
        ApprovalRules = new ApprovalRulesViewModel(_engine);
    }

    internal event Action? Changed;
    internal event Action? EditSettingsRequested;
    internal event Action? MainWindowHidden;
    internal event Action<ConnectedDevice, string>? ChatQuestion;

    internal HostSnapshot Snapshot => _engine.Current;
    internal bool IsReady => _ready && !_stopping;
    internal bool CanPause => _ready && !_stopping && _home?.PauseOrResume.CanExecute(null) == true;
    internal Window? Window => _main?.IsVisible == true ? _main : null;
    internal ApprovalRulesViewModel ApprovalRules { get; }

    internal async Task StartAsync(CancellationToken cancellationToken)
    {
        await _engine.StartAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        _home = new HomeViewModel(_engine);
        _home.ConfirmShare += ConfirmSharingAsync;
        _home.SetTerminalRequested += _setTerminal;
        _home.SetAiCanAddServersRequested += _setAiCanAddServers;
        _home.EditServerRequested += EditServer;
        _home.PauseOrResume.CanExecuteChanged += (_, _) => Changed?.Invoke();
        _activity = new ActivityViewModel(_engine);
        _chat = new ChatViewModel(_engine);
        _engine.ChatChanged += OnChatChanged;
        _bannerViewModel = new BannerViewModel(_engine);
        _bannerViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(BannerViewModel.IsVisible))
            {
                UpdateBanner();
            }
        };
        _engine.Changed += OnEngineChanged;
        _ready = true;
        UpdateBanner();
        UpdateFromEngine();
    }

    internal void Open()
    {
        if (!_ready || _stopping)
        {
            return;
        }

        if (_main is null)
        {
            var window = new MainWindow(_home!, _activity!, _chat!);
            _configureMainWindow(window);
            window.ShowSettings(_settings);
            window.ShowSharingState(Snapshot.RelayOnline, Snapshot.SharingPaused);
            window.ActivityRequested += RefreshActivity;
            window.DevicesRequested += () => RefreshDevices();
            window.ExportRequested += ExportActivity;
            window.ScanRequested += Scan;
            window.SharingSettingsRequested += () => EditSettingsRequested?.Invoke();
            window.RemovalRequested += RemoveDevice;
            window.Closing += (_, args) =>
            {
                if (!_stopping)
                {
                    args.Cancel = true;
                    window.Hide();
                    MainWindowHidden?.Invoke();
                }
            };
            _main = window;
            _applyTheme(window);
        }

        _main.Show();
        if (_main.WindowState == WindowState.Minimized)
        {
            _main.WindowState = WindowState.Normal;
        }
        _main.Activate();
        RefreshOpenPage();
    }

    internal void OpenChat(string? deviceId = null)
    {
        Open();
        _main?.ShowChat(deviceId);
    }

    private void OpenHome()
    {
        Open();
        _main?.ShowHome();
    }

    internal void PauseOrResume() => _home?.PauseOrResume.Execute(null);

    internal void SetUpdateCheckInProgress(bool checking) => _main?.SetUpdateCheckInProgress(checking);

    internal Task PauseAsync() => _engine.PauseAsync();

    internal bool SetRunWithoutAsking(bool on) => _engine.SetRunWithoutAsking(on);

    internal bool KeepRunningWithoutAsking(IReadOnlyList<string> servers) => _engine.KeepRunningWithoutAsking(servers);

    internal void ShowTrayPauseNotice()
    {
        Open();
        _main?.ShowTrayPauseNotice();
    }

    internal void RefreshOpenPage()
    {
        if (_main?.IsVisible != true || _stopping)
        {
            return;
        }
        _main.RefreshUpdateVisibility();
        if (_main.ShowingActivity)
        {
            RefreshActivity();
        }
        if (_main.ShowingDevices)
        {
            RefreshDevices();
        }
        if (_chat?.IsVisible == true && !_refreshingChat)
        {
            _ = RefreshChatAsync(_chat);
        }
    }

    internal void PositionBanner()
    {
        if (_banner is null)
        {
            return;
        }

        OrbPlace? saved;
        try
        {
            saved = _uiState.Orb;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _log.Write($"Orb position could not be read: {exception.Message}");
            saved = _banner.Place;
        }

        _banner.RestorePlace(saved);
    }

    internal void StopAfterDispatcher() => _engine.DisposeAsync().AsTask().GetAwaiter().GetResult();

    public async ValueTask DisposeAsync()
    {
        _stopping = true;
        _bannerViewModel?.Close();
        _engine.Changed -= OnEngineChanged;
        _engine.ChatChanged -= OnChatChanged;
        _chat?.Dispose();
        if (_home is not null)
        {
            _home.SetTerminalRequested -= _setTerminal;
            _home.SetAiCanAddServersRequested -= _setAiCanAddServers;
            _home.EditServerRequested -= EditServer;
        }

        try
        {
            await _engine.DisposeAsync();
        }
        finally
        {
            _codeWindow?.Close();
            _serverWindow?.Close();
            _banner?.Close();
            _main?.Close();
        }
    }

    private void OnEngineChanged(HostSnapshot snapshot)
    {
        _ = _dispatcher.InvokeAsync(UpdateFromEngine, DispatcherPriority.DataBind);
    }

    private void OnChatChanged(ConnectedDevice device, ChatEntry entry)
    {
        if (entry is { From: ChatFrom.Ai, Kind: ChatKind.Question, State: ChatState.Open })
        {
            _ = _dispatcher.InvokeAsync(() =>
            {
                if (!_stopping && Snapshot.ChatDevices.Contains(device.DeviceId, StringComparer.Ordinal))
                {
                    var question = ChatMarkdown.ToPlainText(entry.Text);
                    ChatQuestion?.Invoke(device, question.Length > 100 ? question[..100] : question);
                }
            }, DispatcherPriority.DataBind);
        }
    }

    private void UpdateFromEngine()
    {
        if (_stopping)
        {
            return;
        }

        var snapshot = Snapshot;
        _main?.ShowSharingState(snapshot.RelayOnline, snapshot.SharingPaused);
        if (_code != snapshot.Code)
        {
            _code = snapshot.Code;
            UpdatePairingCode(snapshot);
        }
        if (snapshot.PairingRequestOpen || snapshot.SharingPaused || !snapshot.RelayOnline
            || (snapshot.Code is null && _pairing.CanCopyCode))
        {
            _codeWindow?.Close();
        }
        Changed?.Invoke();
    }

    private void UpdatePairingCode(HostSnapshot snapshot)
    {
        if (snapshot.Code is not { } code || snapshot.PairingRequestOpen || snapshot.SharingPaused || !snapshot.RelayOnline)
        {
            return;
        }

        _pairing.ShowCode(code);
        if (_codeWindow is null)
        {
            var window = new PairingCodeWindow(_pairing);
            _cancelUpdateCheck();
            if (Window is { } owner)
            {
                window.Owner = owner;
            }
            else
            {
                window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
            window.Closed += (_, _) =>
            {
                _codeWindow = null;
                _pairing.ClearCode();
            };
            _codeWindow = window;
            _applyTheme(window);
            window.Show();
        }
        _codeWindow.Activate();
    }

    private void UpdateBanner()
    {
        if (_stopping)
        {
            return;
        }

        if (_bannerViewModel?.IsVisible != true)
        {
            _banner?.Close();
            return;
        }
        if (_banner is null)
        {
            var banner = new BannerWindow(_bannerViewModel, _chat, () => OpenChat(), OpenHome);
            banner.Closing += (_, args) =>
            {
                args.Cancel = !_stopping && _bannerViewModel.IsVisible;
            };
            banner.Closed += (_, _) => _banner = null;
            banner.PlaceChanged += SaveBannerPlace;
            _banner = banner;
            _applyTheme(banner);
            PositionBanner();
            banner.Show();
        }
    }

    private void SaveBannerPlace(OrbPlace place)
    {
        try
        {
            _uiState.SaveOrb(place);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _log.Write($"Orb position could not be saved: {exception.Message}");
        }
    }

    private async Task RefreshChatAsync(ChatViewModel chat)
    {
        _refreshingChat = true;
        try
        {
            await chat.RefreshAsync();
            if (!_stopping)
            {
                _main?.ShowChatStatus(string.Empty);
            }
        }
        catch (Exception exception) when (Program.IsActionError(exception))
        {
            if (!_stopping)
            {
                _main?.ShowChatStatus("Chat history could not be refreshed.");
            }
        }
        finally
        {
            _refreshingChat = false;
        }
    }

    private Task<bool> ConfirmSharingAsync(string warning)
    {
        var answer = warning == HomeViewModel.UnattendedWarning
            ? AskOwner("Run without asking?", warning)
            : AskOwner("Share this server?", warning + "\n\nShare it with connected devices?");
        return Task.FromResult(answer);
    }

    private void EditServer(string? name)
    {
        if (_stopping)
        {
            return;
        }

        if (_serverWindow is { } existing)
        {
            existing.Activate();
            return;
        }

        var window = new AddServerWindow(new AddServerViewModel(_engine, name, ServerProbe.Current));
        if (_main is not null)
        {
            window.Owner = _main;
        }

        _applyTheme(window);
        _serverWindow = window;
        try
        {
            window.ShowDialog();
        }
        finally
        {
            _serverWindow = null;
        }
    }

    private bool AskOwner(string title, string text)
    {
        var owner = Window;
        var answer = owner is null
            ? MessageBox.Show(text, title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
            : MessageBox.Show(owner, text, title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        return answer == MessageBoxResult.Yes;
    }

    private async void Scan()
    {
        _main?.ShowScanStatus("Scanning app settings…", scanning: true);
        try
        {
            var result = await Task.Run(_engine.Scan);
            var message = result.Problems.Count == 0
                ? $"Scan complete. Servers found: {result.Servers.Count}."
                : $"Scan complete. Servers found: {result.Servers.Count}. Some app settings could not be read.";
            if (!_stopping)
            {
                _main?.ShowScanStatus(message, scanning: false);
            }
        }
        catch (Exception exception) when (Program.IsActionError(exception))
        {
            if (!_stopping)
            {
                _main?.ShowScanStatus($"The scan could not finish. {exception.Message}", scanning: false);
            }
        }
    }

    private async void RefreshActivity()
    {
        var version = ++_activityRefreshVersion;
        try
        {
            await _activity!.RefreshAsync();
            if (!_stopping && version == _activityRefreshVersion)
            {
                _main?.ShowActivityStatus(string.Empty);
            }
        }
        catch (Exception exception) when (Program.IsActionError(exception))
        {
            if (!_stopping && version == _activityRefreshVersion)
            {
                _main?.ShowActivityStatus($"Activity could not be refreshed. {exception.Message}");
            }
        }
    }

    private void ExportActivity()
    {
        var dialog = new SaveFileDialog
        {
            Title = "Save activity",
            FileName = "remote-help-activity",
            DefaultExt = ".csv",
            Filter = "CSV files (*.csv)|*.csv",
        };
        if (_main is null || dialog.ShowDialog(_main) != true)
        {
            return;
        }

        try
        {
            var count = _activity!.Export(dialog.FileName);
            _main.ShowExportStatus($"Activity saved. Rows: {count}.");
        }
        catch (Exception exception) when (Program.IsActionError(exception))
        {
            _main.ShowExportStatus($"Activity could not be saved. {exception.Message}");
        }
    }

    private void RefreshDevices()
    {
        try
        {
            var peers = DeviceStorage.ReadList<RelayPeer>(Path.Combine(_settings.DataDirectory, "peers.json"));
            var snapshot = Snapshot;
            var expired = _pendingRemovals.Keys.Where(id => peers.All(peer => peer.DeviceId != id)
                || TimeProvider.System.GetElapsedTime(_pendingRemovals[id]) > TimeSpan.FromSeconds(15)).ToArray();
            foreach (var id in expired)
            {
                _pendingRemovals.Remove(id);
                if (peers.Any(peer => peer.DeviceId == id))
                {
                    _removalStatus = "The relay has not confirmed the removal. Check the connection and try again.";
                }
            }

            var rows = peers.OrderBy(peer => peer.DeviceName, StringComparer.CurrentCultureIgnoreCase)
                .Select(peer => MakeDeviceRow(peer, snapshot)).ToArray();
            _main?.ShowDevices(rows, _removalStatus);
        }
        catch (Exception exception) when (Program.IsActionError(exception))
        {
            _main?.ShowDevices([], $"The paired devices could not be read. {exception.Message}");
        }
    }

    private MainWindow.DeviceRow MakeDeviceRow(RelayPeer peer, HostSnapshot snapshot)
    {
        var pending = _pendingRemovals.ContainsKey(peer.DeviceId);
        var active = snapshot.Sessions.Any(session => session.DeviceId == peer.DeviceId);
        var label = pending ? "Removing…" : active ? "AI connected" : "No AI session";
        return new MainWindow.DeviceRow(peer.DeviceId, peer.DeviceName, label, snapshot.RelayOnline && !pending);
    }

    private async void RemoveDevice(MainWindow.DeviceRow row)
    {
        if (_stopping || !Snapshot.RelayOnline || _pendingRemovals.ContainsKey(row.Id)
            || !AskOwner("Remove this device?", $"Remove {row.Name}? It will need a new pairing code to connect again."))
        {
            return;
        }

        _pendingRemovals.Add(row.Id, TimeProvider.System.GetTimestamp());
        _removalStatus = null;
        RefreshDevices();
        try
        {
            await _engine.RemoveDeviceAsync(row.Id);
        }
        catch (Exception exception) when (Program.IsActionError(exception) || exception is OperationCanceledException)
        {
            _pendingRemovals.Remove(row.Id);
            if (!_stopping)
            {
                _removalStatus = $"The removal could not be sent. {exception.Message}";
                RefreshDevices();
            }
        }
    }
}
