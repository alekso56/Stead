using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using Rmb.Host.Control;
using Rmb.Host.Discovery;
using Rmb.Host.Presentation;
using Rmb.Ui.Theme;
using RelayConnection = Rmb.RelayClient.RelayClient;

namespace Rmb.Host.App.Views;

internal sealed partial class SharingSettingsWindow : Window
{
    private const string FilesServer = "files";
    private readonly HostSettings? _existing;
    private readonly string _directory;
    private readonly string _deviceName;
    private readonly Uri? _relay;
    private readonly ObservableCollection<string> _folders;
    private bool _loading = true;
    private bool _settingNoAsk;
    private IReadOnlyList<KeepChoice> _keepChoices = [];

    internal SharingSettingsWindow(string directory, Uri? defaultRelay, HostSettings? existing,
        ApprovalRulesViewModel? rules = null, Func<bool>? appIsExiting = null, bool showStartAtSignIn = false)
    {
        InitializeComponent();
        WindowFit.Apply(this);
        _directory = directory;
        _existing = existing;
        _deviceName = existing?.DeviceName ?? Environment.MachineName;
        _relay = existing?.RelayUrl ?? defaultRelay;
        _folders = new ObservableCollection<string>(existing?.SharedFolders ?? DefaultFolders());
        FoldersList.ItemsSource = _folders;
        _folders.CollectionChanged += (_, _) => ShowFolderState();
        ShowFolderState();

        Writable.IsChecked = existing?.FilesWritable == true;
        Terminal.IsChecked = existing?.TerminalEnabled == true;
        AiServers.IsChecked = existing?.AiCanAddServers == true;
        UpdateAiServersHint();
        _loading = false;
        if (existing is not null)
        {
            Step.Visibility = Visibility.Collapsed;
            SaveButton.Content = "Save changes";
        }
        else
        {
            NoAsk.Visibility = Visibility.Collapsed;
            KeepOnSection.Visibility = Visibility.Collapsed;
            StartAtSignInCard.Visibility = showStartAtSignIn ? Visibility.Visible : Visibility.Collapsed;
            FirstRunCancelDialog.ConfirmBeforeClosing(this, appIsExiting);
        }

        if (rules is not null)
        {
            ApprovalRules.DataContext = rules;
            ApprovalRules.Visibility = Visibility.Visible;
        }

        if (_relay is null)
        {
            RelaySetup.Visibility = Visibility.Visible;
        }
        PromptKeyboard.SetEscape(this, Close);
    }

    internal HostSettings? Selection { get; private set; }

    internal bool RunWithoutAsking
    {
        get => _existing is not null && NoAsk.IsChecked == true && Terminal.IsChecked == true;
        set
        {
            _settingNoAsk = true;
            try
            {
                NoAsk.IsChecked = _existing is not null && value;
            }
            finally
            {
                _settingNoAsk = false;
            }
        }
    }

    /// <summary>The servers "Keep it on until I turn it off" also covers; null when it isn't ticked (M3n-C1 §3.1).</summary>
    internal IReadOnlyList<string>? KeepServers => RunWithoutAsking && KeepOn.IsChecked == true
        ? [.. KeepFiles.IsChecked == true && Writable.IsChecked == true ? new[] { FilesServer } : [],
            .. _keepChoices.Where(choice => choice.IsChosen).Select(choice => choice.Name)]
        : null;

    /// <summary>Lists the shared servers, and shows what is kept on now.</summary>
    internal void SetKeepChoices(IReadOnlyList<string> servers, UnattendedMode? current)
    {
        // A chosen server that isn't shared right now stays listed, so saving doesn't lose it.
        var chosen = current?.Servers ?? [];
        _keepChoices = servers.Concat(chosen).Where(name => name != FilesServer).Distinct(StringComparer.Ordinal)
            .Select(name => new KeepChoice(name) { IsChosen = chosen.Contains(name, StringComparer.Ordinal) }).ToArray();
        KeepServerList.ItemsSource = _keepChoices;
        KeepFiles.IsChecked = chosen.Contains(FilesServer, StringComparer.Ordinal);
        _settingNoAsk = true;
        try
        {
            KeepOn.IsChecked = current is not null && RunWithoutAsking;
        }
        finally
        {
            _settingNoAsk = false;
        }
    }

    internal bool StartAtSignInSelected => StartAtSignIn.IsChecked == true;

    internal event Action<string>? ErrorShown;

    internal void ShowDiscovery(DiscoveryResult result)
    {
        Discovery.Visibility = Visibility.Visible;
        InitialDiscoveryList.ItemsSource = result.Servers;
        var summary = result.Servers.Count == 0 ? "No servers found." : "You can choose which servers to share from Home after setup.";
        InitialDiscoveryStatus.Text = result.Problems.Count == 0
            ? summary
            : $"{summary} Some app settings could not be read. You can scan again from Home.";
    }

    private static string[] DefaultFolders()
    {
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments, Environment.SpecialFolderOption.DoNotVerify);
        return string.IsNullOrEmpty(documents) ? [] : [documents];
    }

    private void ShowFolderState()
    {
        NoFolders.Visibility = _folders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Writable.IsEnabled = _folders.Count != 0;
    }

    private void AddFolder(object sender, RoutedEventArgs args)
    {
        var picker = new OpenFolderDialog { Title = "Choose folders to share", Multiselect = true };
        if (picker.ShowDialog(this) != true)
        {
            return;
        }

        foreach (var folder in picker.FolderNames.Select(Path.TrimEndingDirectorySeparator))
        {
            if (!_folders.Contains(folder, StringComparer.OrdinalIgnoreCase))
            {
                _folders.Add(folder);
            }
        }
    }

    private void RemoveFolder(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: string folder })
        {
            _folders.Remove(folder);
        }
    }

    private void CloseWindow(object sender, RoutedEventArgs args) => Close();

    private void Save(object sender, RoutedEventArgs args)
    {
        var relay = _relay;
        if (relay is null && (!Uri.TryCreate(RelayAddress.Text.Trim(), UriKind.Absolute, out relay)
            || relay.Scheme is not ("ws" or "wss") || string.IsNullOrWhiteSpace(relay.Host) || relay.UserInfo.Length != 0))
        {
            Error.Text = "Enter an address starting with ws:// or wss://.";
            ErrorShown?.Invoke(Error.Text);
            RelayAddress.BringIntoView();
            RelayAddress.Focus();
            return;
        }

        RelayConnection.ValidateSettings(relay, _deviceName);
        var folders = _folders.ToArray();
        Selection = (_existing ?? new HostSettings(relay, _deviceName, _directory, folders)) with
        {
            SharedFolders = folders,
            FilesWritable = folders.Length != 0 && Writable.IsChecked == true,
            TerminalEnabled = Terminal.IsChecked == true,
            AiCanAddServers = AiServers.IsChecked == true,
        };
        DialogResult = true;
    }

    private void TerminalChanged(object sender, RoutedEventArgs args)
    {
        UpdateAiServersHint();
        if (Terminal.IsChecked != true && NoAsk is not null)
        {
            NoAsk.IsChecked = false;
        }
    }

    private void NoAskChanged(object sender, RoutedEventArgs args)
    {
        if (!_loading && !_settingNoAsk && MessageBox.Show(this, HomeViewModel.RunWithoutAskingWarning,
            "Run commands without asking?", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            NoAsk.IsChecked = false;
        }

        UpdateAiServersHint();
    }

    private void NoAskUnchecked(object sender, RoutedEventArgs args)
    {
        KeepOn.IsChecked = false;
        UpdateAiServersHint();
    }

    private void KeepOnChanged(object sender, RoutedEventArgs args)
    {
        if (!_loading && !_settingNoAsk && MessageBox.Show(this, HomeViewModel.UnattendedWarning,
            "Keep running without asking?", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            KeepOn.IsChecked = false;
        }
    }

    private void UpdateAiServersHint()
    {
        if (AiServersHint is not null)
        {
            AiServersHint.Text = Terminal.IsChecked == true
                ? NoAsk?.IsChecked == true ? "It can add, change or remove servers without asking."
                    : "It asks you before it adds, changes or removes one."
                : "Share Terminal first.";
        }
    }

    private void AiServersChanged(object sender, RoutedEventArgs args)
    {
        if (!_loading && MessageBox.Show(this, HomeViewModel.AiServersWarning, "Let the AI add servers?",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            AiServers.IsChecked = false;
        }
    }

    private sealed class KeepChoice(string name)
    {
        public string Name { get; } = name;

        public bool IsChosen { get; set; }
    }
}
