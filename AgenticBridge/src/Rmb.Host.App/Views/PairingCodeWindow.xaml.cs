using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using Rmb.Host.Presentation;
using Rmb.Ui.Theme;

namespace Rmb.Host.App.Views;

public sealed partial class PairingCodeWindow : Window
{
    private readonly PairingViewModel _pairing;

    public PairingCodeWindow(PairingViewModel pairing)
    {
        InitializeComponent();
        WindowFit.Apply(this);
        _pairing = pairing;
        DataContext = pairing;
        pairing.PropertyChanged += OnPairingChanged;
        Closed += (_, _) => pairing.PropertyChanged -= OnPairingChanged;
        PromptKeyboard.SetEscape(this, Close);
    }

    private void CloseWindow(object sender, RoutedEventArgs args) => Close();

    private void CopyCode(object sender, RoutedEventArgs args)
    {
        if (!_pairing.CanCopyCode)
        {
            return;
        }

        try
        {
            Clipboard.SetText(_pairing.CodeToCopy);
            CopyButton.Content = "Copied";
            CopyError.Visibility = Visibility.Collapsed;
        }
        catch (ExternalException)
        {
            CopyError.Text = "Could not copy the code. Try again.";
            CopyError.Visibility = Visibility.Visible;
        }
    }

    private void OnPairingChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(PairingViewModel.CodeToCopy))
        {
            CopyButton.Content = "Copy code";
            CopyError.Visibility = Visibility.Collapsed;
        }
    }
}
