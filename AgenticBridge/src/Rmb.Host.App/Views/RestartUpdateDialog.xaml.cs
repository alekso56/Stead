using System.Windows;
using System.Windows.Input;
using Rmb.Ui.Theme;

namespace Rmb.Host.App.Views;

internal sealed partial class RestartUpdateDialog : Window
{
    internal RestartUpdateDialog(Window owner, string question)
    {
        InitializeComponent();
        WindowFit.Apply(this);
        Owner = owner;
        Question.Text = question;
        Loaded += (_, _) => Keyboard.Focus(CancelButton);
    }

    private void Restart(object sender, RoutedEventArgs args) => DialogResult = true;
}
