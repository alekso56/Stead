using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using Microsoft.Win32;
using Rmb.Bridge.Presentation;
using Rmb.Install;
using Rmb.Ui.Theme;

namespace Rmb.Bridge.Tray.Views;

public sealed partial class BridgeWindow : Window
{
    private readonly AddPcViewModel _addPc;
    private readonly AdvancedViewModel _advanced;
    private readonly PcsViewModel _pcs;
    private readonly CancellationTokenSource _actions = new();
    private Task? _pcAction;
    private Task? _httpAction;
    private PcRow? _editing;
    private Button? _editSource;
    private bool _closing;

    /// <summary>A PC row's Chat button was clicked; the argument is that PC's alias (contract M3j-C1 §7.4).</summary>
    public event Action<string>? ChatRequested;

    /// <summary>With the "Images from your PCs" card (contract M3n-C1 §6.6).</summary>
    public BridgeWindow(PcsViewModel pcs, AddPcViewModel addPc, AppsViewModel apps, AdvancedViewModel advanced, ChatSettingViewModel chat,
        ImageFolderViewModel images)
        : this(pcs, addPc, apps, advanced, chat)
    {
        ImagesHeading.Text = ImageFolderViewModel.Heading;
        ImagesHelp.Text = ImageFolderViewModel.Help;
        ImagesCard.DataContext = images;
        ImagesCard.Visibility = Visibility.Visible;
    }

    /// <summary>With the "Chat with PC owners" tick box (contract M3j-C1 §7.4).</summary>
    public BridgeWindow(PcsViewModel pcs, AddPcViewModel addPc, AppsViewModel apps, AdvancedViewModel advanced, ChatSettingViewModel chat)
        : this(pcs, addPc, apps, advanced)
    {
        ChatEnabled.Content = ChatSettingViewModel.Label;
        ChatHelp.Text = ChatSettingViewModel.Help;
        ChatSetting.DataContext = chat;
        Resources["BridgeChatVisibility"] = Visibility.Visible;
    }

    public BridgeWindow(PcsViewModel pcs, AddPcViewModel addPc, AppsViewModel apps, AdvancedViewModel advanced)
    {
        InitializeComponent();
        Resources["BridgeChatVisibility"] = Visibility.Collapsed;
        WindowFit.Apply(this);
        Language = XmlLanguage.GetLanguage(CultureInfo.CurrentCulture.IetfLanguageTag);
        _pcs = pcs;
        _addPc = addPc;
        _advanced = advanced;
        PcsPage.DataContext = pcs;
        PairForm.DataContext = addPc;
        AppsCard.DataContext = apps;
        AdvancedPage.DataContext = advanced;
        TokenNotice.Text = AdvancedViewModel.TokenNotice;
        _pcs.PropertyChanged += OnPcsChanged;
        _addPc.PropertyChanged += OnPairChanged;
        UpdateEmptyState();
        UpdateEndpointDetails();
        PcsNav.IsChecked = true;
    }

    internal Func<PcRow, string, CancellationToken, Task>? RenameRequested { get; set; }

    internal Func<PcRow, CancellationToken, Task>? RemoveRequested { get; set; }

    internal event Action? HiddenToTray;

    internal void SetUpdatePrompt(UpdatePromptViewModel? prompt) => UpdateCard.DataContext = prompt;

    internal void SetUpdateCheckInProgress(bool checking) => UpdateCard.IsEnabled = !checking;

    internal void RefreshUpdateVisibility()
    {
        if (UpdateCard.DataContext is UpdatePromptViewModel prompt
            && (UpdateCard.Visibility == Visibility.Visible) != prompt.IsVisible)
        {
            prompt.Refresh();
        }
    }

    internal async Task CloseForExitAsync()
    {
        _closing = true;
        IsEnabled = false;
        try
        {
            await _actions.CancelAsync();
            await Task.WhenAll(_pcAction ?? Task.CompletedTask, _httpAction ?? Task.CompletedTask);
        }
        finally
        {
            Close();
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!_closing && IsVisible)
        {
            e.Cancel = true;
            DismissToken();
            Hide();
            HiddenToTray?.Invoke();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _pcs.PropertyChanged -= OnPcsChanged;
        _addPc.PropertyChanged -= OnPairChanged;
        _advanced.DismissToken();
        _actions.Dispose();
        base.OnClosed(e);
    }

    private void SelectPage(object sender, RoutedEventArgs e)
    {
        var pcsSelected = sender == PcsNav;
        PcsPage.Visibility = pcsSelected ? Visibility.Visible : Visibility.Collapsed;
        AdvancedPage.Visibility = pcsSelected ? Visibility.Collapsed : Visibility.Visible;
        if (pcsSelected)
        {
            DismissToken();
        }
    }

    private void OnPcsChanged(object? sender, PropertyChangedEventArgs e) => UpdateEmptyState();

    private void UpdateEmptyState() => Show(EmptyPcs, _pcs.Rows.Count == 0);

    private void ShowPairForm(object sender, RoutedEventArgs e)
    {
        ClosePcEdit(restoreFocus: false);
        ShowMessage(PcMessage, string.Empty);
        Show(PairForm, true);
        PairForm.BringIntoView();
        PairCode.Focus();
    }

    private void CancelPair(object sender, RoutedEventArgs e)
    {
        Show(PairForm, false);
        ShowMessage(PcMessage, string.Empty);
        AddPcButton.Focus();
    }

    private async void SubmitPairOnEnter(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && PairButton.IsEnabled)
        {
            e.Handled = true;
            await StartPairAsync();
        }
    }

    private async void PairPc(object sender, RoutedEventArgs e) => await StartPairAsync();

    private async Task StartPairAsync()
    {
        if (_addPc.CanPair && _pcAction is not { IsCompleted: false })
        {
            await (_pcAction = RunPcActionAsync(async () =>
            {
                ShowMessage(PcMessage, "Contacting the other PC…");
                await _addPc.PairAsync(_actions.Token);
                ShowMessage(PcMessage, _addPc.ResultText);
                if (_addPc.ResultText == "Paired")
                {
                    _addPc.Code = string.Empty;
                    _addPc.Alias = string.Empty;
                    Show(PairForm, false);
                }
            }));
        }
    }

    private void OnPairChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AddPcViewModel.ConfirmText) && _addPc.ConfirmText.Length > 0)
        {
            ShowMessage(PcMessage, string.Empty);
            Show(PairConfirmation, true);
            PairConfirmation.BringIntoView();
        }
    }

    private void RenamePc(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PcRow row } source && RenameRequested is not null)
        {
            OpenPcEdit(row, source, rename: true);
        }
    }

    private void OpenPcChat(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PcRow { CanOpenChat: true } row })
        {
            ChatRequested?.Invoke(row.Alias);
        }
    }

    private void RemovePc(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PcRow row } source && RemoveRequested is not null)
        {
            OpenPcEdit(row, source, rename: false);
        }
    }

    private void OpenPcEdit(PcRow row, Button source, bool rename)
    {
        _editing = row;
        _editSource = source;
        Show(PairForm, false);
        Show(EditPcForm, true);
        Show(NewAlias, rename);
        EditPcPrompt.Text = rename ? $"Short name for tools on {row.DeviceName}" : $"Remove {row.DeviceName} from this Bridge?";
        NewAlias.Text = row.Alias;
        ApplyPcEditButton.Content = rename ? "Save name" : "Remove";
        ShowMessage(PcMessage, string.Empty);
        EditPcForm.BringIntoView();
        if (rename)
        {
            NewAlias.Focus();
            NewAlias.SelectAll();
        }
        else
        {
            ApplyPcEditButton.Focus();
        }
    }

    private void CancelPcEdit(object sender, RoutedEventArgs e)
    {
        ClosePcEdit(restoreFocus: true);
        ShowMessage(PcMessage, string.Empty);
    }

    private void ClosePcEdit(bool restoreFocus)
    {
        Show(EditPcForm, false);
        if (restoreFocus && _editSource?.Focus() != true)
        {
            AddPcButton.Focus();
        }
        _editing = null;
        _editSource = null;
    }

    private async void SubmitEditOnEnter(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await ApplyPcEditAsync();
        }
    }

    private async void ApplyPcEdit(object sender, RoutedEventArgs e) => await ApplyPcEditAsync();

    private async Task ApplyPcEditAsync()
    {
        if (_editing is not { } row || _pcAction is { IsCompleted: false })
        {
            return;
        }

        var rename = NewAlias.IsVisible;
        var newAlias = NewAlias.Text;
        if (rename && newAlias == row.Alias)
        {
            ClosePcEdit(restoreFocus: true);
            return;
        }

        await (_pcAction = RunPcActionAsync(async () =>
        {
            ShowMessage(PcMessage, rename ? "Saving the short name…" : "Removing the paired PC…");
            if (rename)
            {
                await RenameRequested!(row, newAlias, _actions.Token);
            }
            else
            {
                await RemoveRequested!(row, _actions.Token);
            }

            ClosePcEdit(restoreFocus: false);
            ShowMessage(PcMessage, rename ? "Short name saved. Refresh the app’s tools to see it." : "PC removed.");
        }));
    }

    private async Task RunPcActionAsync(Func<Task> action)
    {
        SetPcControlsEnabled(false);
        try
        {
            await action();
        }
        catch (OperationCanceledException) when (_actions.IsCancellationRequested)
        {
            // The Bridge is exiting.
        }
        catch (Exception exception) when (BridgeApplication.IsActionError(exception))
        {
            ShowMessage(PcMessage, exception.Message, error: true);
        }
        finally
        {
            Show(PairConfirmation, false);
            SetPcControlsEnabled(true);
            if (!_closing && PcsPage.IsVisible)
            {
                RestorePcFocus();
            }
        }
    }

    private void RestorePcFocus()
    {
        if (EditPcForm.IsVisible)
        {
            if (NewAlias.IsVisible)
            {
                NewAlias.Focus();
            }
            else
            {
                ApplyPcEditButton.Focus();
            }
        }
        else if (PairForm.IsVisible)
        {
            PairCode.Focus();
        }
        else
        {
            AddPcButton.Focus();
        }
    }

    private void SetPcControlsEnabled(bool enabled)
    {
        AddPcButton.IsEnabled = enabled;
        PcRows.IsEnabled = enabled;
        PairForm.IsEnabled = enabled;
        EditPcForm.IsEnabled = enabled;
    }

    private async void ToggleHttp(object sender, RoutedEventArgs e) =>
        await (_httpAction = ChangeHttpAsync(HttpEnabled.IsChecked == true));

    private void ChangeChat(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: ChatSettingViewModel setting } box || setting.IsOn == box.IsChecked)
        {
            return;
        }

        try
        {
            setting.IsOn = box.IsChecked == true;
            ShowMessage(ChatSettingMessage, string.Empty);
        }
        catch (Exception exception) when (BridgeApplication.IsActionError(exception))
        {
            box.SetCurrentValue(CheckBox.IsCheckedProperty, setting.IsOn);
            ShowMessage(ChatSettingMessage, $"Could not change the chat setting. {exception.Message}", error: true);
        }
    }

    private void ChangeImageFolder(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ImageFolderViewModel images })
        {
            return;
        }

        var dialog = new OpenFolderDialog
        {
            Title = "Choose the folder for images",
            InitialDirectory = Directory.Exists(images.Folder) ? images.Folder : string.Empty,
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            images.Change(dialog.FolderName);
        }
        catch (Exception exception) when (BridgeApplication.IsActionError(exception))
        {
            images.Report($"Could not change the folder. {exception.Message}");
        }
    }

    private void OpenImageFolder(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ImageFolderViewModel images })
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(images.Folder);
            // The trailing separator makes Windows open a folder, never a program of the same name.
            var folder = Path.TrimEndingDirectorySeparator(images.Folder) + Path.DirectorySeparatorChar;
            using var explorer = Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
            images.Report(string.Empty);
        }
        catch (Exception exception) when (BridgeApplication.IsActionError(exception) || exception is Win32Exception)
        {
            images.Report($"Could not open the folder. {exception.Message}");
        }
    }

    private async Task ChangeHttpAsync(bool enabled)
    {
        HttpEnabled.IsEnabled = false;
        CopyTokenButton.IsEnabled = false;
        ShowMessage(HttpMessage, enabled ? "Starting the endpoint…" : "Stopping the endpoint…");
        try
        {
            // AdvancedViewModel uses synchronous delegates. Keep the host's start and stop off the dispatcher.
            await Task.Run(() => _advanced.IsEnabled = enabled, _actions.Token);
            if (!AdvancedPage.IsVisible)
            {
                _advanced.DismissToken();
            }
            ShowMessage(HttpMessage, string.Empty);
        }
        catch (OperationCanceledException) when (_actions.IsCancellationRequested)
        {
            // The Bridge is exiting.
        }
        catch (Exception exception) when (BridgeApplication.IsActionError(exception))
        {
            ShowMessage(HttpMessage, $"Could not change the endpoint. {exception.Message}", error: true);
        }
        finally
        {
            HttpEnabled.GetBindingExpression(CheckBox.IsCheckedProperty)?.UpdateTarget();
            UpdateEndpointDetails();
            HttpEnabled.IsEnabled = true;
            CopyTokenButton.IsEnabled = true;
        }
    }

    private void CopyToken(object sender, RoutedEventArgs e)
    {
        try
        {
            _advanced.Copy.Execute(null);
            UpdateEndpointDetails();
            ShowMessage(HttpMessage, "Token copied.");
            HttpEnabled.Focus();
        }
        catch (ExternalException exception)
        {
            ShowMessage(HttpMessage, $"Could not copy the token. {exception.Message}", error: true);
        }
    }

    private void UpdateEndpointDetails()
    {
        Show(EndpointDetails, _advanced.IsEnabled);
        Show(TokenDetails, _advanced.Token is not null);
    }

    private void DismissToken()
    {
        if (_httpAction is not { IsCompleted: false })
        {
            _advanced.DismissToken();
            UpdateEndpointDetails();
        }
    }

    private static void Show(UIElement element, bool visible) =>
        element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    private static void ShowMessage(TextBlock element, string message, bool error = false)
    {
        element.Text = message;
        element.SetResourceReference(TextBlock.ForegroundProperty, error ? "Error" : "OnSurfaceVariant");
        Show(element, message.Length > 0);
    }
}
