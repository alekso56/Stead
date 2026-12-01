using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using Rmb.Host.Core;
using Rmb.Host.Presentation;
using Rmb.Install;
using Rmb.Ui.Theme;

namespace Rmb.Host.App.Views;

public sealed partial class MainWindow : Window
{
    private static readonly Geometry SharingMark = Geometry.Parse("M2,8 L7,13 16,3");
    private static readonly Geometry PausedMark = Geometry.Parse("M4,2 V14 M10,2 V14");
    private static readonly Geometry OfflineMark = Geometry.Parse("M3,3 L13,13 M3,13 L13,3");
    private readonly HomeViewModel _home;
    private ShareRowViewModel[] _shared = [];
    private ShareRowViewModel[] _discovered = [];
    private DeviceRow[] _devices = [];
    private Func<bool, bool>? _setSignIn;
    private Action? _restartUpdate;

    public MainWindow(HomeViewModel home, ActivityViewModel activity)
    {
        InitializeComponent();
        WindowFit.Apply(this);
        Language = XmlLanguage.GetLanguage(CultureInfo.CurrentCulture.IetfLanguageTag);
        _home = home;
        HomePage.DataContext = home;
        ActivityPage.DataContext = activity;
        home.PropertyChanged += OnHomeChanged;
        Closed += (_, _) => home.PropertyChanged -= OnHomeChanged;
        HomeNav.IsChecked = true;
        UpdateShareRows();
        ShowSharingState(online: home.LetSomeoneConnect.CanExecute(null), paused: false);
        ActivitySummary.Text = ActivityDescription(90);
    }

    internal event Action? SharingSettingsRequested;
    internal event Action? ScanRequested;
    internal event Action? ActivityRequested;
    internal event Action? ExportRequested;
    internal event Action? DevicesRequested;
    internal event Action<DeviceRow>? RemovalRequested;

    internal bool ShowingActivity => ActivityNav.IsChecked == true;
    internal bool ShowingDevices => DevicesNav.IsChecked == true;

    internal void ShowSharingState(bool online, bool paused)
    {
        if (!paused)
        {
            TrayNotice.Visibility = Visibility.Collapsed;
        }

        SharingIcon.SetResourceReference(Border.BackgroundProperty, online && !paused ? "SuccessContainer" : "SecondaryContainer");
        SharingGlyph.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, online && !paused ? "Success" : "OnSecondaryContainer");
        SharingGlyph.Data = !online ? OfflineMark : paused ? PausedMark : SharingMark;
    }

    internal void ShowTrayPauseNotice() => TrayNotice.Visibility = Visibility.Visible;

    internal void SetUpdatePrompt(UpdatePromptViewModel? prompt, Action restart)
    {
        UpdateCard.DataContext = prompt;
        _restartUpdate = restart;
        if (prompt is not null)
        {
            void UpdateRestartAvailability(object? sender, EventArgs args) =>
                RestartUpdateButton.IsEnabled = prompt.Restart.CanExecute(null);

            UpdateRestartAvailability(null, EventArgs.Empty);
            prompt.Restart.CanExecuteChanged += UpdateRestartAvailability;
            Closed += (_, _) => prompt.Restart.CanExecuteChanged -= UpdateRestartAvailability;
        }
    }

    internal void SetUpdateCheckInProgress(bool checking) => UpdateCard.IsEnabled = !checking;

    internal void RefreshUpdateVisibility()
    {
        if (UpdateCard.DataContext is UpdatePromptViewModel prompt
            && (UpdateCard.Visibility == Visibility.Visible) != prompt.IsVisible)
        {
            prompt.Refresh();
        }
    }

    internal void ConfigureSignIn(bool enabled, Func<bool, bool> setSignIn)
    {
        _setSignIn = setSignIn;
        StartAtSignIn.IsChecked = enabled;
        StartAtSignInCard.Visibility = Visibility.Visible;
    }

    private void ChangeStartAtSignIn(object sender, RoutedEventArgs args)
    {
        var enabled = StartAtSignIn.IsChecked == true;
        if (_setSignIn?.Invoke(enabled) == false)
        {
            StartAtSignIn.IsChecked = !enabled;
        }
    }

    private void RestartToUpdate(object sender, RoutedEventArgs args) => _restartUpdate?.Invoke();

    internal void ShowSettings(HostSettings settings)
    {
        ActivitySummary.Text = ActivityDescription(settings.ActivityRetentionDays);
        SettingsDevice.Text = $"This PC: {settings.DeviceName}";
        SettingsRelay.Text = $"Relay: {settings.RelayUrl.Host}";
    }

    internal void ShowDevices(DeviceRow[] devices, string? status)
    {
        if (!_devices.SequenceEqual(devices))
        {
            _devices = devices;
            DeviceRows.ItemsSource = _devices;
        }

        DevicesStatus.Text = status ?? (_devices.Length == 0 ? "No paired devices." : string.Empty);
        DevicesStatus.Visibility = string.IsNullOrEmpty(DevicesStatus.Text) ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void ShowScanStatus(string text, bool scanning)
    {
        ShowStatus(ScanStatus, text);
        ScanButton.IsEnabled = !scanning;
    }

    internal void ShowExportStatus(string text) => ShowStatus(ExportStatus, text);

    internal void ShowActivityStatus(string text) => ShowStatus(ActivityStatus, text);

    private static void ShowStatus(TextBlock element, string text)
    {
        element.Text = text;
        element.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string ActivityDescription(int days) =>
        $"Everything the AI asked to do, newest first. Kept {days.ToString(CultureInfo.CurrentCulture)} days on this PC.";

    private void OnHomeChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(HomeViewModel.Rows))
        {
            UpdateShareRows();
        }
    }

    private void UpdateShareRows()
    {
        var shared = _home.Rows.Where(row => row.Kind != "discovered").ToArray();
        var discovered = _home.Rows.Where(row => row.Kind == "discovered").ToArray();
        if (!_shared.SequenceEqual(shared))
        {
            _shared = shared;
            SharedRows.ItemsSource = shared;
        }

        if (!_discovered.SequenceEqual(discovered))
        {
            _discovered = discovered;
            DiscoveredRows.ItemsSource = discovered;
        }

        EmptyDiscovery.Visibility = _discovered.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SelectPage(object sender, RoutedEventArgs args)
    {
        HomePage.Visibility = sender == HomeNav ? Visibility.Visible : Visibility.Collapsed;
        ActivityPage.Visibility = sender == ActivityNav ? Visibility.Visible : Visibility.Collapsed;
        DevicesPage.Visibility = sender == DevicesNav ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = sender == SettingsNav ? Visibility.Visible : Visibility.Collapsed;
        if (sender == ActivityNav)
        {
            ActivityRequested?.Invoke();
        }
        if (sender == DevicesNav)
        {
            DevicesRequested?.Invoke();
        }
    }

    private void EditSharing(object sender, RoutedEventArgs args) => SharingSettingsRequested?.Invoke();

    private void ScanAgain(object sender, RoutedEventArgs args) => ScanRequested?.Invoke();

    private void ExportActivity(object sender, RoutedEventArgs args) => ExportRequested?.Invoke();

    private void RemoveDevice(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: DeviceRow row })
        {
            RemovalRequested?.Invoke(row);
        }
    }

    internal sealed record DeviceRow(string Id, string Name, string Status, bool CanRemove);
}
