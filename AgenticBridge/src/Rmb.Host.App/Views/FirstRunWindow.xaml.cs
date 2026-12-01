using System.Windows;
using Rmb.Host.Presentation;
using Rmb.Ui.Theme;

namespace Rmb.Host.App.Views;

public sealed partial class FirstRunWindow : Window
{
    public FirstRunWindow(FirstRunViewModel firstRun) : this(firstRun, appIsExiting: null)
    {
    }

    internal FirstRunWindow(FirstRunViewModel firstRun, Func<bool>? appIsExiting)
    {
        InitializeComponent();
        WindowFit.Apply(this);
        DataContext = firstRun;
        firstRun.Completed += Continue;
        Closed += (_, _) => firstRun.Completed -= Continue;
        PromptKeyboard.SetEscape(this, Close);
        FirstRunCancelDialog.ConfirmBeforeClosing(this, appIsExiting);
    }

    private void Continue() => DialogResult = true;

    private void CloseWindow(object sender, RoutedEventArgs args) => Close();

    private void ShowLogDetails(object sender, RoutedEventArgs args) =>
        MessageBox.Show(this,
            "Activity records who asked, what they asked for, when it happened, how it was decided, and the result. "
            + "Passwords, keys and tokens are removed. The log stays on this PC for 90 days. You can export it from Activity.",
            "What is stored?", MessageBoxButton.OK, MessageBoxImage.Information);
}
