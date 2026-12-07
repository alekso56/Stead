using System.ComponentModel;
using System.Globalization;
using System.Windows;
using Rmb.Host.Presentation;
using Rmb.Ui.Theme;

namespace Rmb.Host.App.Views;

public sealed partial class BannerWindow : Window
{
    private readonly Action? _openChat;

    public BannerWindow(BannerViewModel banner)
    {
        InitializeComponent();
        WindowFit.Apply(this);
        DataContext = banner;
        SizeChanged += (_, _) => PositionAtTop();
    }

    internal BannerWindow(BannerViewModel banner, ChatViewModel? chat, Action openChat) : this(banner)
    {
        _openChat = openChat;
        if (chat is not null)
        {
            void OnChatChanged(object? sender, PropertyChangedEventArgs args)
            {
                if (args.PropertyName == nameof(ChatViewModel.UnreadTotal))
                {
                    UpdateChatButton(chat.UnreadTotal);
                }
            }

            UpdateChatButton(chat.UnreadTotal);
            chat.PropertyChanged += OnChatChanged;
            Closed += (_, _) => chat.PropertyChanged -= OnChatChanged;
        }
    }

    private void UpdateChatButton(int unread)
    {
        ChatButton.Content = $"Chat {unread.ToString(CultureInfo.CurrentCulture)}";
        ChatButton.Visibility = unread > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenChat(object sender, RoutedEventArgs args) => _openChat?.Invoke();

    internal void PositionAtTop()
    {
        var workArea = SystemParameters.WorkArea;
        Top = workArea.Top;
        Left = workArea.Left + Math.Max(0, (workArea.Width - ActualWidth) / 2);
    }
}
