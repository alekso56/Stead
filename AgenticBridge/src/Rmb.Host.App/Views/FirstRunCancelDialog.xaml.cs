using System.Windows;
using System.Windows.Input;
using Rmb.Ui.Theme;

namespace Rmb.Host.App.Views;

internal sealed partial class FirstRunCancelDialog : Window
{
    private FirstRunCancelDialog()
    {
        InitializeComponent();
        WindowFit.Apply(this);
        Loaded += (_, _) => Keyboard.Focus(KeepButton);
    }

    internal static void ConfirmBeforeClosing(Window owner, Func<bool>? appIsExiting)
    {
        FirstRunCancelDialog? question = null;
        var confirmed = false;
        var pending = false;

        bool NeedsConfirmation() =>
            owner.IsVisible && owner.DialogResult != true && !confirmed && appIsExiting?.Invoke() != true;

        owner.Closing += (_, args) =>
        {
            if (!NeedsConfirmation())
            {
                // End the modal loop before an app-requested close disposes the owner.
                if (question?.IsVisible == true)
                {
                    question.Close();
                }
                return;
            }

            args.Cancel = true;
            if (pending)
            {
                return;
            }

            pending = true;
            // Let the original close finish so the app can still close the owner during the question.
            _ = owner.Dispatcher.InvokeAsync(() =>
            {
                try
                {
                    if (!NeedsConfirmation())
                    {
                        return;
                    }

                    question = new FirstRunCancelDialog { Owner = owner };
                    if (question.ShowDialog() == true)
                    {
                        confirmed = true;
                        owner.Close();
                    }
                }
                finally
                {
                    question = null;
                    pending = false;
                }
            });
        };
    }

    private void CloseApp(object sender, RoutedEventArgs args) => DialogResult = true;
}
