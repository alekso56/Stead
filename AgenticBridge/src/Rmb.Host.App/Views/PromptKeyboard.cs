using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Rmb.Host.App.Views;

internal static class PromptKeyboard
{
    internal static void SetEscape(Window window, Action escape)
    {
        window.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.Escape)
            {
                args.Handled = true;
                escape();
            }
        };
    }

    internal static void SetDeny(Window window, Button denyButton, ICommand deny)
    {
        window.Loaded += (_, _) => Keyboard.Focus(denyButton);
        SetEscape(window, () => deny.Execute(null));
        window.Closed += (_, _) => deny.Execute(null);
    }
}
