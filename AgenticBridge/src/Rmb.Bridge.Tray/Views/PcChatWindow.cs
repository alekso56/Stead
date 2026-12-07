using System.Collections.ObjectModel;
using System.Windows;
using Rmb.Bridge.Presentation;
using Rmb.Ui.Theme;

namespace Rmb.Bridge.Tray.Views;

/// <summary>One PC's conversation, read-only, with a Close button (contract M3j-C1 §7.4).</summary>
public sealed partial class PcChatWindow : Window
{
    private readonly ObservableCollection<PcChatLine> _lines = [];

    public PcChatWindow(PcChatViewModel view)
    {
        InitializeComponent();
        WindowFit.Apply(this);
        EmptyConversation.Text = PcChatViewModel.EmptyText;
        Conversation.ItemsSource = _lines;
        Update(view);
    }

    /// <summary>Shows the PC's current entries while the window is open.</summary>
    public void Update(PcChatViewModel view)
    {
        Title = view.Title;

        // Leave unchanged rows in place so new entries do not interrupt selection.
        while (_lines.Count > view.Lines.Count)
        {
            _lines.RemoveAt(_lines.Count - 1);
        }

        for (var index = 0; index < view.Lines.Count; index++)
        {
            var line = view.Lines[index];
            if (index == _lines.Count)
            {
                _lines.Add(line);
            }
            else if (_lines[index] != line)
            {
                _lines[index] = line;
            }
        }

        EmptyConversation.Visibility = _lines.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CloseChat(object sender, RoutedEventArgs e) => Close();
}
