using System.Windows;
using Rmb.Host.Presentation;
using Rmb.Ui.Theme;

namespace Rmb.Host.App.Views;

public sealed partial class PairRequestWindow : Window
{
    public PairRequestWindow(PairingViewModel pairing)
    {
        InitializeComponent();
        WindowFit.Apply(this);
        DataContext = pairing;
        PromptKeyboard.SetDeny(this, DenyButton, pairing.Deny);
    }
}
