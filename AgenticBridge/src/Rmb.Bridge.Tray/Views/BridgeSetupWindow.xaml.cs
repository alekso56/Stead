using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using Rmb.Bridge.App;
using Rmb.Bridge.Presentation;
using Rmb.Ui.Theme;

namespace Rmb.Bridge.Tray.Views;

internal sealed partial class BridgeSetupWindow : Window
{
    private readonly BridgeSetupViewModel _setup;
    private readonly string _directory;

    internal BridgeSetupWindow(BridgeSetupViewModel setup, string directory)
    {
        InitializeComponent();
        WindowFit.Apply(this);
        _setup = setup;
        _directory = directory;
        DataContext = setup;
        Loaded += (_, _) => Keyboard.Focus(DeviceName);
    }

    private void Save(object sender, RoutedEventArgs args)
    {
        if (!_setup.TrySave(out var relay, out var deviceName))
        {
            ShowError(_setup.ErrorText);
            return;
        }

        try
        {
            BridgeSetup.Create(_directory, relay, deviceName);
        }
        catch (Exception exception)
        {
            ShowError(exception.Message);
            return;
        }

        DialogResult = true;
    }

    private void ShowError(string message)
    {
        ErrorMessage.Text = message;
        if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
        {
            UIElementAutomationPeer.CreatePeerForElement(ErrorMessage)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }
}
