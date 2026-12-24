using System.Collections.ObjectModel;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Rmb.Bridge.App;
using Rmb.Bridge.Presentation;
using Rmb.Bridge.Tray.Views;
using Rmb.Install;
using Rmb.RelayClient;
using Rmb.Ui.Theme;

namespace Rmb.Bridge.Tray;

internal sealed class BridgeApplication : IDisposable
{
    private static readonly TimeSpan FirstUpdateDelay = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan UpdateInterval = TimeSpan.FromHours(6);
    private readonly Application _application;
    private readonly SingleInstance _instance;
    private readonly BridgeOptions _options;
    private readonly UpdateCoordinator? _updates;
    private readonly UpdatePromptViewModel? _updatePrompt;
    private readonly UpdatedNotice? _updated;
    private readonly Action<string> _log;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ObservableCollection<PcRow> _rows = [];
    private readonly Dictionary<string, (PairedTarget Target, PcChatWindow Window)> _chatWindows = new(StringComparer.Ordinal);
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private BridgeTrayIcon? _tray;
    private BridgeSession? _session;
    private BridgeSetupWindow? _setupWindow;
    private BridgeWindow? _window;
    private Task? _service;
    private Task? _listener;
    private Task? _updateCheck;
    private DateTimeOffset _nextUpdateCheck;
    private bool _dark;
    private bool _openRequested;
    private bool _trayNoticeShown;
    private bool _exiting;

    internal BridgeApplication(Application application, SingleInstance instance, BridgeOptions options,
        UpdateCoordinator? updates, string[] restartArguments, UpdatedNotice? updated, Action<string> log)
    {
        _application = application;
        _instance = instance;
        _options = options;
        _updates = updates;
        _updatePrompt = updates is null ? null : new UpdatePromptViewModel(updates,
            BridgeOptions.RestartArguments(restartArguments), "Your AI apps lose the Bridge's tools until you restart them.");
        _updated = updated;
        _log = log;
        _application.Startup += Start;
        _timer.Tick += Refresh;
    }

    private async void Start(object sender, StartupEventArgs e)
    {
        try
        {
            _dark = WindowsAppTheme.IsDark();
            ThemeManager.Apply(_application.Resources, _dark);
            _listener = _instance.ListenAsync(_application.Dispatcher, Open, _lifetime.Token);
            _nextUpdateCheck = TimeProvider.System.GetUtcNow() + FirstUpdateDelay;
            _timer.Start();
            if (!ShowSetupIfNeeded())
            {
                _log("Bridge setup canceled");
                await ExitAsync();
                return;
            }

            _tray = new BridgeTrayIcon(Open, Exit, _application.Resources);
            if (_updated is { } updated)
            {
                _tray.ShowUpdatedNotice($"The Bridge was updated to {updated.To}. {updated.Notes}".TrimEnd());
                var logNotes = updated.Notes.Length == 0 ? "" : $" {updated.Notes}";
                _log($"UPDATED {updated.From} -> {updated.To}{logNotes}");
            }

            await HiddenService.EndAsync(_options.DataDirectory, TimeSpan.FromSeconds(10), _lifetime.Token);
            if (_exiting)
            {
                return;
            }

            var ready = new TaskCompletionSource<BridgeSession>(TaskCreationOptions.RunContinuationsAsynchronously);
            _service = Task.Run(() => BridgeService.RunAsync(_options.DataDirectory, ready, _lifetime.Token));
            var completed = await Task.WhenAny(ready.Task, _service, _listener);
            if (!_exiting && completed == ready.Task)
            {
                _session = await ready.Task;
                _session.ChatLog.Changed += OnChatChanged;
                if (BridgeStartup.ShouldOpenWindow(_options.Background, _openRequested, _session.Snapshot().Length))
                {
                    Open();
                }
                completed = await Task.WhenAny(_service, _listener);
            }

            if (!_exiting)
            {
                await completed;
                await ExitAsync(completed == _service ? "The Bridge service stopped." : "The Bridge could no longer receive Open requests.");
            }
        }
        catch (Exception exception)
        {
            await ExitAsync($"Bridge could not run. {exception.GetBaseException().Message}");
        }
    }

    private bool ShowSetupIfNeeded()
    {
        try
        {
            File.GetAttributes(BridgeSettings.PathIn(_options.DataDirectory));
            return true;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            // Only a missing settings file needs setup.
        }

        var relay = typeof(BridgeApplication).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "RelayUrl")?.Value;
        var setup = new BridgeSetupViewModel(relay is null ? null : new Uri(relay, UriKind.Absolute), Environment.MachineName);
        var window = new BridgeSetupWindow(setup, _options.DataDirectory);
        ThemeManager.Apply(window.Resources, _dark);
        window.SourceInitialized += (_, _) => WindowsAppTheme.ApplyTitleBar(window, _dark);
        _setupWindow = window;
        try
        {
            return window.ShowDialog() == true;
        }
        finally
        {
            _setupWindow = null;
        }
    }

    private void Open()
    {
        if (_exiting)
        {
            return;
        }
        if (_setupWindow is { } setupWindow)
        {
            setupWindow.Activate();
            return;
        }
        if (_session is not { } session)
        {
            _openRequested = true;
            return;
        }

        try
        {
            if (_window is null)
            {
                RefreshRows(session);
                var connector = AppCommands.CreateConnector(_options.Folders, _options.DataDirectory, _options.ClaudeCli);
                var addPc = new AddPcViewModel(async (code, alias, confirmation, cancellationToken) =>
                {
                    var result = await session.Pairing.PairAsync(code, alias, (_, number) => confirmation.Report(number), cancellationToken);
                    if (result.DeviceId is not null)
                    {
                        await session.ReloadAsync(cancellationToken);
                        RefreshRows(session);
                    }
                    return new PairOutcome(result.DeviceId is not null, result.RefusalReason);
                });
                var advanced = new AdvancedViewModel(session.HttpUrl,
                    () => session.EnableHttpAsync(_lifetime.Token).GetAwaiter().GetResult(),
                    () => session.DisableHttpAsync().GetAwaiter().GetResult(),
                    Clipboard.SetText);
                var chat = new ChatSettingViewModel(session.ChatWithOwners, on =>
                {
                    session.SetChat(on);
                    RefreshRows(session);
                });
                var images = new ImageFolderViewModel(session.ImageFolder, session.SetImageFolder);
                var window = new BridgeWindow(new PcsViewModel(_rows), addPc, new AppsViewModel(connector), advanced, chat, images)
                {
                    RenameRequested = async (row, alias, token) =>
                    {
                        await session.RenameAsync(row.Alias, alias, token);
                        RefreshRows(session);
                    },
                    RemoveRequested = async (row, token) =>
                    {
                        if (await session.Pairing.RemoveAsync(row.Alias, token) is null)
                        {
                            throw new InvalidOperationException("That PC is no longer paired.");
                        }
                        RefreshRows(session);
                    },
                };
                window.SetUpdatePrompt(_updatePrompt);
                window.SetUpdateCheckInProgress(_updateCheck is { IsCompleted: false });
                ThemeManager.Apply(window.Resources, _dark);
                window.SourceInitialized += (_, _) => WindowsAppTheme.ApplyTitleBar(window, _dark);
                window.HiddenToTray += ShowFirstCloseNotice;
                window.ChatRequested += OpenChat;
                _window = window;
            }

            _window.Show();
            if (_window.WindowState == WindowState.Minimized)
            {
                _window.WindowState = WindowState.Normal;
            }
            _window.Activate();
        }
        catch (Exception exception) when (IsActionError(exception))
        {
            Program.ShowError($"Could not open the Bridge window. {exception.Message}");
        }
    }

    private void OpenChat(string alias)
    {
        if (_exiting || _session is not { ChatWithOwners: true } session || session.ReadChat(alias) is not { } chat)
        {
            return;
        }

        var peer = chat.Target.Peer;
        if (_chatWindows.TryGetValue(peer.DeviceId, out var existing))
        {
            if (existing.Target.Peer.PublicKey == peer.PublicKey)
            {
                existing.Window.Update(new PcChatViewModel(peer.DeviceName, chat.Entries));
                if (existing.Window.WindowState == WindowState.Minimized)
                {
                    existing.Window.WindowState = WindowState.Normal;
                }
                existing.Window.Activate();
                return;
            }

            existing.Window.Close();
        }

        var window = new PcChatWindow(new PcChatViewModel(chat.Target.Peer.DeviceName, chat.Entries)) { Owner = _window };
        ThemeManager.Apply(window.Resources, _dark);
        window.SourceInitialized += (_, _) => WindowsAppTheme.ApplyTitleBar(window, _dark);
        window.Closed += (_, _) => _chatWindows.Remove(peer.DeviceId);
        _chatWindows.Add(peer.DeviceId, (chat.Target, window));
        window.Show();
    }

    private void OnChatChanged(string alias) => _application.Dispatcher.BeginInvoke(() => RefreshChat(alias));

    private void RefreshChat(string alias)
    {
        if (_exiting || _session is not { } session)
        {
            return;
        }

        foreach (var (deviceId, existing) in _chatWindows.Where(item => item.Value.Target.Alias == alias).ToArray())
        {
            if (session.ReadChatForPeer(deviceId) is { } chat && existing.Target.Peer.PublicKey == chat.Target.Peer.PublicKey)
            {
                _chatWindows[deviceId] = (chat.Target, existing.Window);
                existing.Window.Update(new PcChatViewModel(chat.Target.Peer.DeviceName, chat.Entries));
            }
            else
            {
                existing.Window.Close();
            }
        }
    }

    private void ShowFirstCloseNotice()
    {
        if (_trayNoticeShown || _tray is not { } tray)
        {
            return;
        }

        var path = Path.Combine(_options.DataDirectory, "ui-state.json");
        try
        {
            try
            {
                _trayNoticeShown = DeviceStorage.Read<UiState>(path).TrayNoticeShown;
            }
            catch (FileNotFoundException)
            {
                // The window has never been closed for this data folder.
            }

            if (!_trayNoticeShown)
            {
                DeviceStorage.Write(path, new UiState(TrayNoticeShown: true));
                _trayNoticeShown = true;
                tray.ShowRunningNotice();
            }
        }
        catch (Exception exception) when (IsActionError(exception))
        {
            Program.ShowError($"Could not save the Bridge tray notification state. {exception.Message}");
        }
    }

    private void Refresh(object? sender, EventArgs e)
    {
        if (_session is { } session && _window is not null)
        {
            RefreshRows(session);
            _window.RefreshUpdateVisibility();
        }
        var dark = WindowsAppTheme.IsDark();
        if (dark != _dark)
        {
            _dark = dark;
            ThemeManager.Apply(_application.Resources, dark);
            _tray?.ApplyTheme(_application.Resources);
            Window? window = _setupWindow;
            window ??= _window;
            if (window is not null)
            {
                ThemeManager.Apply(window.Resources, dark);
                WindowsAppTheme.ApplyTitleBar(window, dark);
            }
            foreach (var chat in _chatWindows.Values)
            {
                ThemeManager.Apply(chat.Window.Resources, dark);
                WindowsAppTheme.ApplyTitleBar(chat.Window, dark);
            }
        }

        if (!_exiting && _updates is { } updates && _updateCheck is not { IsCompleted: false }
            && TimeProvider.System.GetUtcNow() >= _nextUpdateCheck)
        {
            _updateCheck = CheckForUpdatesAsync(updates, _lifetime.Token);
        }
    }

    private async Task CheckForUpdatesAsync(UpdateCoordinator updates, CancellationToken cancellationToken)
    {
        _window?.SetUpdateCheckInProgress(true);
        try
        {
            await Task.Run(() => updates.CheckAsync(cancellationToken), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The app is exiting.
        }
        catch (Exception exception) when (IsActionError(exception))
        {
            _log($"UPDATE UNAVAILABLE {exception.GetType().Name}");
        }
        finally
        {
            _nextUpdateCheck = TimeProvider.System.GetUtcNow() + UpdateInterval;
            if (!_exiting)
            {
                _window?.SetUpdateCheckInProgress(false);
                _updatePrompt?.Refresh();
            }
        }
    }

    private void RefreshRows(BridgeSession session)
    {
        var chatOn = session.ChatWithOwners;
        var current = session.Snapshot().Select(item => new PcRow(item.Target.Alias, item.Target.Peer.DeviceName,
            PcStatus.Text(item.Online, item.PendingApprovals))
        {
            ChatText = item.UsesChat is { } usesChat ? PcStatus.ChatText(item.Online, chatOn, usesChat) : string.Empty,
            CanOpenChat = chatOn,
        }).ToArray();

        // Keep unchanged row controls alive so polling does not interrupt keyboard navigation.
        for (var index = _rows.Count - 1; index >= 0; index--)
        {
            if (!current.Any(row => row.Alias == _rows[index].Alias))
            {
                _rows.RemoveAt(index);
            }
        }
        foreach (var row in current)
        {
            var index = 0;
            while (index < _rows.Count && _rows[index].Alias != row.Alias)
            {
                index++;
            }
            if (index == _rows.Count)
            {
                _rows.Add(row);
            }
            else if (_rows[index] != row)
            {
                _rows[index] = row;
            }
        }
    }

    private async void Exit() => await ExitAsync();

    private async Task ExitAsync(string? error = null)
    {
        if (_exiting)
        {
            return;
        }
        _exiting = true;
        _timer.Stop();
        if (_session is { } session)
        {
            session.ChatLog.Changed -= OnChatChanged;
        }

        try
        {
            await _lifetime.CancelAsync();
            var closing = _window?.CloseForExitAsync() ?? Task.CompletedTask;
            await Task.WhenAll(closing, _service ?? Task.CompletedTask, _listener ?? Task.CompletedTask, _updateCheck ?? Task.CompletedTask);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            // The service was cancelled during startup.
        }
        catch (Exception exception)
        {
            error ??= $"Bridge could not shut down cleanly. {exception.GetBaseException().Message}";
        }
        finally
        {
            _tray?.Dispose();
            _tray = null;
            if (error is not null)
            {
                Program.ShowError(error);
            }
            _application.Shutdown(error is null ? 0 : 1);
        }
    }

    internal static bool IsActionError(Exception exception) => exception is IOException or WebException or SocketException
        or ArgumentException or UnauthorizedAccessException or InvalidOperationException or JsonException or FormatException
        or CryptographicException or TimeoutException or System.Net.WebSockets.WebSocketException or OperationCanceledException;

    public void Dispose()
    {
        _timer.Stop();
        _lifetime.Cancel();
        _tray?.Dispose();
        _lifetime.Dispose();
    }

    private sealed record UiState(bool TrayNoticeShown);
}
