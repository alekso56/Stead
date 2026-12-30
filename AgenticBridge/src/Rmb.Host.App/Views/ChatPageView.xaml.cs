using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Rmb.ChatText;
using Rmb.Host.Control;
using Rmb.Host.Files;
using Rmb.Host.Presentation;

namespace Rmb.Host.App.Views;

public sealed partial class ChatPageView : UserControl
{
    private const double BottomTolerance = 1;
    private ChatViewModel? _chat;
    private DispatcherOperation? _finishShowingNewest;
    private bool _updatingPicker;
    private bool _showNewestOnFirstLayout = true;

    private ChatPictures? _pictures;

    public ChatPageView()
    {
        InitializeComponent();
        StartPictures();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                StartPictures();
            }
            else
            {
                StopPictures();
            }
        };
    }

    public static readonly DependencyProperty PictureFactoryProperty = DependencyProperty.Register(
        nameof(PictureFactory), typeof(Func<ChatPicture, UIElement>), typeof(ChatPageView));

    public event Action<ActivityEntry>? ActivityCallRequested;

    /// <summary>Makes the pictures of the messages; a new one for each visit reads them again (M3o-C3 §4.3).</summary>
    public Func<ChatPicture, UIElement>? PictureFactory
    {
        get => (Func<ChatPicture, UIElement>?)GetValue(PictureFactoryProperty);
        private set => SetValue(PictureFactoryProperty, value);
    }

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
        StopPictures();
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
        if (sender is FrameworkElement { DataContext: ToolCallViewModel { Activity: var activity } })
        {
            ActivityCallRequested?.Invoke(activity);
        }
    }

    private void StartPictures()
    {
        if (_pictures is null)
        {
            var pictures = _pictures = new ChatPictures((path, cancellationToken) =>
                _chat?.ReadPictureAsync(path, cancellationToken) ?? Task.FromCanceled<SharedImage>(new CancellationToken(canceled: true)));
            PictureFactory = picture => new ChatPictureView(picture, pictures.LoadAsync(picture.Path), KeepNewestInView);
        }
    }

    // Also frees the memory the pictures took.
    private void StopPictures()
    {
        _pictures?.Stop();
        _pictures = null;
        PictureFactory = null;
    }

    private void KeepNewestInView(Action change)
    {
        var conversation = Timeline.Template.FindName("Conversation", Timeline) as ScrollViewer;
        var newestInView = conversation is not null && IsAtBottom(conversation);
        change();
        if (newestInView)
        {
            ShowNewest(conversation!);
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
