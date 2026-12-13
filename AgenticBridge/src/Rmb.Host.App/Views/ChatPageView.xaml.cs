using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Rmb.Host.Control;
using Rmb.Host.Presentation;

namespace Rmb.Host.App.Views;

public sealed partial class ChatPageView : UserControl
{
    private const double BottomTolerance = 1;
    private ChatViewModel? _chat;
    private DispatcherOperation? _finishShowingNewest;
    private bool _updatingPicker;
    private bool _showNewestOnFirstLayout = true;

    public ChatPageView() => InitializeComponent();

    internal event Action<ActivityEntry>? ActivityCallRequested;

    internal void ShowStatus(string text)
    {
        HistoryStatus.Text = text;
        HistoryStatus.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void Bind(ChatViewModel chat)
    {
        _chat = chat;
        DataContext = chat;
        chat.PropertyChanged += ChatChanged;
        UpdatePicker();
    }

    internal void Unbind()
    {
        _finishShowingNewest?.Abort();
        _finishShowingNewest = null;
        if (_chat is { } chat)
        {
            chat.PropertyChanged -= ChatChanged;
            _chat = null;
        }
    }

    private void ChatChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(ChatViewModel.Devices) or nameof(ChatViewModel.SelectedDeviceId))
        {
            UpdatePicker();
        }

        if (args.PropertyName is nameof(ChatViewModel.SelectedDeviceId) or nameof(ChatViewModel.Items)
            && Timeline.Template.FindName("Conversation", Timeline) is ScrollViewer conversation
            && (args.PropertyName == nameof(ChatViewModel.SelectedDeviceId) || IsAtBottom(conversation)))
        {
            ShowNewest(conversation);
        }
    }

    private void UpdatePicker()
    {
        if (_chat is not { } chat)
        {
            return;
        }

        _updatingPicker = true;
        try
        {
            DevicePicker.ItemsSource = chat.Devices;
            DevicePicker.SelectedValue = chat.SelectedDeviceId;
        }
        finally
        {
            _updatingPicker = false;
        }
    }

    private void SelectDevice(object sender, SelectionChangedEventArgs args)
    {
        if (!_updatingPicker && _chat is { } chat && DevicePicker.SelectedValue is string id)
        {
            chat.SelectedDeviceId = id;
        }
    }

    private void SendMessage(object sender, RoutedEventArgs args) => _chat?.Send();

    private void ComposerKeyDown(object sender, KeyEventArgs args)
    {
        if (IsSendKey(args))
        {
            _chat?.Send();
            args.Handled = true;
        }
    }

    private void AnswerChoice(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: string questionId, Content: string choice })
        {
            _chat?.Answer(questionId, choice);
        }
    }

    private void SendReply(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: TextBox reply })
        {
            AnswerReply(reply);
        }
    }

    private void ReplyKeyDown(object sender, KeyEventArgs args)
    {
        if (sender is TextBox reply && IsSendKey(args))
        {
            AnswerReply(reply);
            args.Handled = true;
        }
    }

    private void AnswerReply(TextBox reply)
    {
        if (_chat is { } chat && reply.DataContext is ChatItemViewModel { CanAnswer: true, QuestionId: { } id })
        {
            chat.Answer(id, reply.Text);
            if (chat.Problem is null)
            {
                reply.Clear();
            }
        }
    }

    private static bool IsSendKey(KeyEventArgs args) => args.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None;

    private void OpenActivityCall(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: ChatItemViewModel { Activity: { } activity } })
        {
            ActivityCallRequested?.Invoke(activity);
        }
    }

    private void TimelineScrolled(object sender, ScrollChangedEventArgs args)
    {
        if (args.OriginalSource != sender || sender is not ScrollViewer conversation || args.ViewportHeight <= 0)
        {
            return;
        }

        if (_showNewestOnFirstLayout)
        {
            _showNewestOnFirstLayout = false;
            ShowNewest(conversation);
        }
        else if (_finishShowingNewest is not null && !IsAtBottom(conversation))
        {
            // Realizing the last entries can change the virtualized height during the scroll.
            conversation.ScrollToVerticalOffset(conversation.ScrollableHeight);
        }
    }

    private void ShowNewest(ScrollViewer conversation)
    {
        conversation.ScrollToBottom();
        _finishShowingNewest ??= Dispatcher.InvokeAsync(() => { _finishShowingNewest = null; }, DispatcherPriority.Loaded);
    }

    private static bool IsAtBottom(ScrollViewer conversation) =>
        conversation.ScrollableHeight - conversation.VerticalOffset < BottomTolerance;
}
