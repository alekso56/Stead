using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using Rmb.Host.App.Views;
using Rmb.Host.Core;
using Rmb.Host.Discovery;
using Rmb.Host.Presentation;
using Rmb.Install;
using Rmb.RelayClient;
using Rmb.Ui.Theme;

namespace Rmb.Host.App;

internal sealed class HostApplication : IDisposable
{
    private static readonly HostSnapshot Offline = new(false, false, [], null, [], [], 0, false, []);
    private static readonly TimeSpan FirstUpdateDelay = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan UpdateInterval = TimeSpan.FromHours(6);
    private readonly Application _app;
    private readonly HostPreferences _preferences;
    private readonly SingleInstance _instance;
    private readonly RollingLog _log;
    private readonly HostSignIn? _signIn;
    private readonly UpdateCoordinator? _updates;
    private readonly UpdatePromptViewModel? _updatePrompt;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly TrayWatchdog _trayWatchdog = new(TimeProvider.System, TimeSpan.FromSeconds(30));
    private readonly TrayIcon _tray;
    private HostSession? _session;
    private HostSettings? _settings;
    private Window? _setup;
    private UpdatedNotice? _updated;
    private DateTimeOffset _nextUpdateCheck;
    private CancellationTokenSource? _updateCheckCancellation;
    private Task? _updateCheck;
    private Task? _listener;
    private Task? _stoppingSession;
    private bool _dark;
    private bool _openRequested;
    private bool _changingSettings;
    private bool _exiting;
    private bool _trayPausePending;
    private bool _firstCloseHandled;
    private bool _trayNoticePending;
    private ReasonSessionEnding? _windowsExitReason;

    internal HostApplication(Application app, HostPreferences preferences, SingleInstance instance, RollingLog log,
        HostSignIn? signIn, UpdateCoordinator? updates, string[] restartArguments, UpdatedNotice? updated)
    {
        _app = app;
        _preferences = preferences;
        _instance = instance;
        _log = log;
        _signIn = signIn;
        _updates = updates;
        _updatePrompt = updates is null ? null : new UpdatePromptViewModel(updates, restartArguments);
        _updated = updated;
        _tray = new TrayIcon(Open, () => _session?.PauseOrResume(), () => _ = ExitAsync("Exit selected in the tray menu"));
        _timer.Tick += OnTimer;
        _app.Startup += OnStartup;
        _app.DispatcherUnhandledException += OnUiError;
        _app.SessionEnding += (_, args) => _windowsExitReason = args.ReasonSessionEnding;
        _app.Exit += OnExit;
    }

    private async void OnStartup(object sender, StartupEventArgs args)
    {
        try
        {
            // Register before loading settings or starting any part of the Host.
            _dark = WindowsAppTheme.IsDark();
            ThemeManager.Apply(_app.Resources, _dark);
            UpdateTray();
            RegisterTray();
            _nextUpdateCheck = TimeProvider.System.GetUtcNow() + FirstUpdateDelay;
            _timer.Start();
            _listener = StartActivationListenerAsync();
            var settings = _preferences.Load();
            if (settings is null)
            {
                if (_preferences.AutoStart)
                {
                    await ExitAsync("Sign-in startup requires first-run setup");
                    return;
                }

                settings = await FirstRunAsync();
                if (settings is null)
                {
                    if (!IsAppExiting())
                    {
                        await ExitAsync("First-run setup canceled");
                    }
                    return;
                }
                _openRequested = true;
            }

            if (!_exiting)
            {
                await StartSessionAsync(settings);
            }
        }
        catch (OperationCanceledException) when (_exiting)
        {
            // Exit was requested during initialization.
        }
        catch (Exception exception)
        {
            await ExitAsync("Startup failed", $"Remote help could not start. {exception.Message}", showError: !_preferences.AutoStart);
        }
    }

    private async Task StartActivationListenerAsync()
    {
        try
        {
            await _instance.ListenAsync(_app.Dispatcher, Open, _lifetime.Token);
        }
        catch (Exception exception) when (Program.IsActionError(exception))
        {
            // Call Exit separately so it can await this listener.
            _ = _app.Dispatcher.InvokeAsync(() => ExitAsync("Activation listener failed",
                $"Remote help could not handle an Open request. {exception.Message}"));
        }
    }

    private async Task<HostSettings?> FirstRunAsync()
    {
        if (ShowSetup(new FirstRunWindow(new FirstRunViewModel(), IsAppExiting)) != true || IsAppExiting())
        {
            return null;
        }

        var sharing = new SharingSettingsWindow(_preferences.DirectoryPath, HostPreferences.PackagedRelay(),
            existing: null, appIsExiting: IsAppExiting, showStartAtSignIn: _signIn is not null);
        var discovery = await Task.Run(() => ServerDiscovery.Scan(UserFolders.Current()), _lifetime.Token);
        if (IsAppExiting())
        {
            return null;
        }

        sharing.ShowDiscovery(discovery);
        if (ShowSetup(sharing) != true || IsAppExiting())
        {
            return null;
        }

        var settings = sharing.Selection!;
        _preferences.Save(settings);
        if (_signIn is not null)
        {
            SetSignIn(sharing.StartAtSignInSelected);
        }
        return settings;
    }

    private bool IsAppExiting() => _exiting || _windowsExitReason is not null;

    private bool? ShowSetup(Window window)
    {
        _setup = window;
        if (window is SharingSettingsWindow sharing)
        {
            sharing.ErrorShown += LogDialogError;
        }
        ApplyWindowTheme(window);
        try
        {
            return window.ShowDialog();
        }
        finally
        {
            _setup = null;
        }
    }

    private async Task StartSessionAsync(HostSettings settings)
    {
        var session = new HostSession(settings, _preferences.UiState, _app.Dispatcher, ApplyWindowTheme, _log, SetTerminalAsync,
            SetAiCanAddServersAsync, ConfigureMainWindow, CancelUpdateCheck);
        _settings = settings;
        _session = session;
        session.Changed += UpdateTray;
        session.EditSettingsRequested += EditSettings;
        session.MainWindowHidden += OnMainWindowHidden;
        session.ChatQuestion += OnChatQuestion;
        await session.StartAsync(_lifetime.Token);
        if (_exiting)
        {
            return;
        }

        await ApplyTrayPauseAsync();
        if (_openRequested && !_exiting)
        {
            _openRequested = false;
            session.Open();
        }
    }

    private async Task StopSessionAsync()
    {
        var session = _session;
        _session = null;
        if (session is not null)
        {
            session.Changed -= UpdateTray;
            session.EditSettingsRequested -= EditSettings;
            session.MainWindowHidden -= OnMainWindowHidden;
            session.ChatQuestion -= OnChatQuestion;
            UpdateTray();
            _stoppingSession = session.DisposeAsync().AsTask();
        }
        if (_stoppingSession is { } stopping)
        {
            await stopping;
            _stoppingSession = null;
        }
    }

    private void OnChatQuestion(ConnectedDevice device, string question)
    {
        if (!_exiting && _session is { } session)
        {
            _tray.ShowChatQuestion($"{device.Name} asks: {question}", () =>
            {
                if (!_exiting && _session == session)
                {
                    session.OpenChat(device.DeviceId);
                }
            });
        }
    }

    private void Open()
    {
        if (_exiting)
        {
            return;
        }
        if (_setup is { IsVisible: true } window)
        {
            window.Activate();
        }
        else if (_session is { IsReady: true } session)
        {
            session.Open();
        }
        else
        {
            _openRequested = true;
        }
    }

    private async void EditSettings() => await ChangeSharingSettingsAsync(SelectSharingSettings);

    private Task SetTerminalAsync(bool enabled) => ChangeSharingSettingsAsync((settings, _) =>
        settings.TerminalEnabled == enabled ? null : new SharingSelection(settings with { TerminalEnabled = enabled }));

    private Task SetAiCanAddServersAsync(bool enabled) => ChangeSharingSettingsAsync((settings, _) =>
        settings.AiCanAddServers == enabled ? null : new SharingSelection(settings with { AiCanAddServers = enabled }));

    private sealed record SharingSelection(HostSettings Settings, bool? RunWithoutAsking = null, IReadOnlyList<string>? KeepServers = null);

    private SharingSelection? SelectSharingSettings(HostSettings settings, HostSession current)
    {
        var window = new SharingSettingsWindow(_preferences.DirectoryPath, defaultRelay: null, settings, current.ApprovalRules)
        {
            RunWithoutAsking = current.Snapshot.RunWithoutAsking,
        };
        var snapshot = current.Snapshot;
        window.SetKeepChoices(snapshot.Shared.Where(item => item.Kind is not ("files" or "terminal")).Select(item => item.Name)
            .Concat(snapshot.Discovered.Where(item => item.Shared).Select(item => item.Name)).ToArray(), snapshot.Unattended);
        if (current.Window is { } owner)
        {
            window.Owner = owner;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }

        if (ShowSetup(window) != true)
        {
            return null;
        }

        return new SharingSelection(window.Selection!, window.RunWithoutAsking, window.KeepServers);
    }

    private void ApplyRunWithoutAsking(HostSession session, SharingSelection selection)
    {
        if (selection.KeepServers is { } servers)
        {
            if (!session.KeepRunningWithoutAsking(servers))
            {
                ShowError("Running without asking could not be kept on. Remote help will ask you before each command.");
            }
        }
        else if (selection.RunWithoutAsking is { } on)
        {
            session.SetRunWithoutAsking(on);
        }
    }

    private async Task ChangeSharingSettingsAsync(Func<HostSettings, HostSession, SharingSelection?> select)
    {
        if (_changingSettings || IsAppExiting() || _session is not { } current || _settings is not { } settings)
        {
            return;
        }

        _changingSettings = true;
        try
        {
            if (select(settings, current) is not { } selection || IsAppExiting())
            {
                return;
            }

            var selected = selection.Settings;
            if (settings.SharedFolders.SequenceEqual(selected.SharedFolders) && settings.FilesWritable == selected.FilesWritable
                && settings.TerminalEnabled == selected.TerminalEnabled && settings.AiCanAddServers == selected.AiCanAddServers)
            {
                ApplyRunWithoutAsking(current, selection);
                return;
            }

            try
            {
                _preferences.Save(selected);
            }
            catch (Exception exception) when (Program.IsActionError(exception))
            {
                ShowError($"Sharing settings could not be saved. {exception.Message}");
                return;
            }

            if (selection is { RunWithoutAsking: not null, KeepServers: null })
            {
                // Before the restart: the new session must not start with a mode the owner just turned off.
                current.SetRunWithoutAsking(false);
            }

            _openRequested = true;
            await StopSessionAsync();
            if (!_exiting)
            {
                await StartSessionAsync(selected);
                if (!_exiting && _session is { } restarted)
                {
                    ApplyRunWithoutAsking(restarted, selection);
                }
            }
        }
        catch (OperationCanceledException) when (_exiting)
        {
            // Exit was requested while applying the new settings.
        }
        catch (Exception exception)
        {
            await ExitAsync("Applying sharing settings failed", $"Remote help could not apply your sharing settings. {exception.Message}");
        }
        finally
        {
            _changingSettings = false;
        }
    }

    private void UpdateTray() => _tray.Update(_session?.Snapshot ?? Offline, _app.Resources, _dark, _session?.CanPause == true);

    private void ApplyWindowTheme(Window window)
    {
        ThemeManager.Apply(window.Resources, _dark);
        window.SourceInitialized += (_, _) => WindowsAppTheme.ApplyTitleBar(window, _dark);
    }

    private void ConfigureMainWindow(MainWindow window)
    {
        window.SetUpdatePrompt(_updatePrompt, () => RestartForUpdate(window));
        window.SetUpdateCheckInProgress(_updateCheckCancellation is not null);
        if (_signIn is not null)
        {
            window.ConfigureSignIn(_signIn.IsEnabled, SetSignIn);
        }
    }

    private bool SetSignIn(bool enabled)
    {
        var signIn = _signIn!;
        try
        {
            signIn.SetEnabled(enabled);
            return true;
        }
        catch (Exception exception) when (Program.IsActionError(exception) || exception is System.Security.SecurityException)
        {
            ShowError($"Remote help could not change the start at sign-in setting. {exception.Message}");
            return false;
        }
    }

    private void RestartForUpdate(MainWindow window)
    {
        if (IsAppExiting() || _updateCheckCancellation is not null || _updatePrompt is not { } prompt)
        {
            return;
        }

        var devices = _session?.Snapshot.Sessions.Select(device => device.Name).Distinct().ToArray() ?? [];
        if (devices.Length > 0)
        {
            var message = devices.Length == 1
                ? $"{devices[0]} is connected. Restarting ends its session. Restart now?"
                : $"{string.Join(", ", devices)} are connected. Restarting ends their sessions. Restart now?";
            var question = new RestartUpdateDialog(window, message);
            ApplyWindowTheme(question);
            if (question.ShowDialog() != true || IsAppExiting() || _updateCheckCancellation is not null)
            {
                return;
            }
        }

        if (prompt.Restart.CanExecute(null))
        {
            prompt.Restart.Execute(null);
        }
    }

    private void CancelUpdateCheck() => _updateCheckCancellation?.Cancel();

    private void ConsiderUpdateCheck()
    {
        if (_updates is not { } updates || _updateCheckCancellation is not null || IsAppExiting()
            || TimeProvider.System.GetUtcNow() < _nextUpdateCheck
            || _app.Windows.Cast<Window>().Any(window => window.IsVisible
                && window is ApprovalWindow or PairRequestWindow or PairingCodeWindow or RestartUpdateDialog)
            || _session?.Snapshot is { PendingApprovals: > 0 } or { PairingRequestOpen: true })
        {
            return;
        }

        _updateCheck = CheckForUpdatesAsync(updates);
    }

    private async Task CheckForUpdatesAsync(UpdateCoordinator updates)
    {
        using var check = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _updateCheckCancellation = check;
        _session?.SetUpdateCheckInProgress(true);
        try
        {
            await Task.Run(() => updates.CheckAsync(check.Token), check.Token);
            if (!check.IsCancellationRequested)
            {
                _nextUpdateCheck = TimeProvider.System.GetUtcNow() + UpdateInterval;
            }
        }
        catch (OperationCanceledException) when (check.IsCancellationRequested)
        {
            // The check remains due after the owner answers the prompt.
        }
        catch (Exception exception) when (Program.IsActionError(exception))
        {
            _log.Write($"UPDATE UNAVAILABLE {exception.GetType().Name}");
            _nextUpdateCheck = TimeProvider.System.GetUtcNow() + UpdateInterval;
        }
        finally
        {
            _updateCheckCancellation = null;
            _session?.SetUpdateCheckInProgress(false);
            if (!IsAppExiting())
            {
                _updatePrompt?.Refresh();
            }
        }
    }

    private async void OnTimer(object? sender, EventArgs args)
    {
        var registered = _tray.IsRegistered;
        var action = _trayWatchdog.Check(registered);
        if (action != TrayAction.None)
        {
            _log.Write($"Tray action: {action}");
        }

        switch (action)
        {
            case TrayAction.Reregister:
                RegisterTray();
                break;
            case TrayAction.PauseSharing:
                _trayPausePending = true;
                break;
        }

        await ApplyTrayPauseAsync();
        if (_exiting)
        {
            return;
        }

        if (registered)
        {
            ShowFirstCloseNotice();
        }

        var dark = WindowsAppTheme.IsDark();
        if (_dark != dark)
        {
            _dark = dark;
            ThemeManager.Apply(_app.Resources, dark);
            foreach (Window window in _app.Windows)
            {
                ThemeManager.Apply(window.Resources, dark);
                WindowsAppTheme.ApplyTitleBar(window, dark);
            }
            UpdateTray();
        }

        _session?.PositionBanner();
        _session?.RefreshOpenPage();
        ConsiderUpdateCheck();
    }

    private void RegisterTray()
    {
        try
        {
            _tray.Register();
            if (_updated is { } updated && _tray.IsRegistered)
            {
                _tray.ShowUpdatedNotice($"Remote help was updated to {updated.To}. {updated.Notes}".TrimEnd());
                var logNotes = updated.Notes.Length == 0 ? "" : $" {updated.Notes}";
                _log.Write($"UPDATED {updated.From} -> {updated.To}{logNotes}");
                _updated = null;
            }
        }
        catch (Win32Exception exception)
        {
            _log.Write($"Tray registration failed: {exception.Message}");
        }
    }

    private async Task ApplyTrayPauseAsync()
    {
        if (!_trayPausePending || _exiting || _session is not { IsReady: true } session)
        {
            return;
        }

        _trayPausePending = false;
        try
        {
            var pause = session.Snapshot.SharingPaused ? Task.CompletedTask : session.PauseAsync();
            if (session.Snapshot.SharingPaused)
            {
                session.ShowTrayPauseNotice();
            }

            await pause;
        }
        catch (Exception exception) when (Program.IsActionError(exception))
        {
            ShowError($"Remote help could not pause sharing cleanly. {exception.Message}");
        }
    }

    private void OnMainWindowHidden()
    {
        if (_firstCloseHandled || _exiting || _windowsExitReason is not null)
        {
            return;
        }

        _firstCloseHandled = true;
        try
        {
            _trayNoticePending = !_preferences.HasShownTrayNotice();
        }
        catch (Exception exception) when (Program.IsActionError(exception))
        {
            _log.Write($"Tray notice preference could not be read: {exception.Message}");
            _trayNoticePending = true;
        }

        if (_trayNoticePending && _tray.IsRegistered)
        {
            ShowFirstCloseNotice();
        }
    }

    private void ShowFirstCloseNotice()
    {
        if (!_trayNoticePending)
        {
            return;
        }

        try
        {
            _tray.ShowRunningNotice();
            _trayNoticePending = false;
            _preferences.SaveTrayNoticeShown();
        }
        catch (Exception exception) when (Program.IsActionError(exception) || exception is Win32Exception)
        {
            _log.Write($"Tray notice could not be shown or saved: {exception.Message}");
        }
    }

    private async Task ExitAsync(string reason, string? error = null, bool showError = true)
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;
        _timer.Stop();
        try
        {
            _setup?.Close();
            await _lifetime.CancelAsync();
            if (_updateCheck is not null)
            {
                await _updateCheck;
            }
            await StopSessionAsync();
            if (_listener is not null)
            {
                await _listener;
            }
        }
        catch (Exception exception)
        {
            error = error is null ? $"Remote help could not shut down cleanly. {exception.Message}" : $"{error}\n\n{exception.Message}";
        }
        finally
        {
            _log.Write(error is null ? $"Exit: {reason}" : $"Exit: {reason}. {error}");
            if (error is not null && showError)
            {
                ShowError(error);
            }
            _app.Shutdown(error is null ? 0 : 1);
        }
    }

    private void OnExit(object? sender, ExitEventArgs args)
    {
        if (!_exiting)
        {
            var reason = _windowsExitReason?.ToString() ?? "Application shutdown";
            _log.Write($"Exit: {reason} (exit code {args.ApplicationExitCode})");
        }
    }

    private void OnUiError(object sender, DispatcherUnhandledExceptionEventArgs args)
    {
        if (Program.IsActionError(args.Exception))
        {
            args.Handled = true;
            ShowError(args.Exception.Message);
        }
    }

    private void ShowError(string message)
    {
        LogDialogError(message);
        if (_session?.Window is { } window)
        {
            MessageBox.Show(window, message, "Remote help", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        else
        {
            Program.ShowError(message);
        }
    }

    private void LogDialogError(string message) => _log.Write("Dialog error: " + message);

    public void Dispose()
    {
        _timer.Stop();
        _lifetime.Cancel();
        try
        {
            _session?.StopAfterDispatcher();
        }
        finally
        {
            _tray.Dispose();
            _lifetime.Dispose();
        }
    }
}
