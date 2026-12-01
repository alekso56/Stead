using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Rmb.Host.Presentation;

namespace Rmb.Host.App.Views;

/// <summary>A selectable command with disclosure based on its wrapped line count.</summary>
public sealed partial class ActivityCommandView : UserControl
{
    private const int CollapsedLines = 4;
    private const int ClipboardCannotOpen = unchecked((int)0x800401D0);
    private bool _expanded;
    private bool _disclosureUpdatePending;

    public ActivityCommandView()
    {
        InitializeComponent();
        CommandText.MaxHeight = CollapsedHeight;
        CommandText.SizeChanged += UpdateDisclosure;
        CommandText.TextChanged += QueueDisclosureUpdate;
        DataContextChanged += (_, _) =>
        {
            _expanded = false;
            CommandText.MaxHeight = CollapsedHeight;
            ShowCommand.Content = "Show all";
            CopyStatus.Visibility = Visibility.Collapsed;
            QueueDisclosureUpdate(this, EventArgs.Empty);
        };
    }

    private void QueueDisclosureUpdate(object? sender, EventArgs args)
    {
        if (_disclosureUpdatePending)
        {
            return;
        }

        _disclosureUpdatePending = true;
        // Loaded runs after layout, even when recycling changes the text without changing the row's size.
        // Coalesce data changes so each realized row queues at most one check of its latest text.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _disclosureUpdatePending = false;
            UpdateDisclosure(this, EventArgs.Empty);
        }));
    }

    // Use the font's line height so all four lines fit at the active display scale.
    private double CollapsedHeight => CollapsedLines * CommandText.FontFamily.LineSpacing * CommandText.FontSize;

    private void UpdateDisclosure(object? sender, EventArgs args)
    {
        var visibility = CommandText.LineCount > CollapsedLines ? Visibility.Visible : Visibility.Collapsed;
        if (ShowCommand.Visibility != visibility)
        {
            ShowCommand.Visibility = visibility;
        }
    }

    private void ToggleCommand(object sender, RoutedEventArgs args)
    {
        _expanded = !_expanded;
        CommandText.MaxHeight = _expanded ? double.PositiveInfinity : CollapsedHeight;
        ShowCommand.Content = _expanded ? "Show less" : "Show all";
        CommandText.ScrollToHome();
    }

    private void CopyCommand(object sender, RoutedEventArgs args)
    {
        try
        {
            if (DataContext is not ActivityRowViewModel row)
            {
                return;
            }

            Clipboard.SetText(row.Details);
            CopyStatus.Visibility = Visibility.Collapsed;
        }
        catch (ExternalException exception) when (exception.ErrorCode == ClipboardCannotOpen)
        {
            CopyStatus.Text = "Clipboard is busy. Try Copy again.";
            CopyStatus.Visibility = Visibility.Visible;
        }
    }
}
