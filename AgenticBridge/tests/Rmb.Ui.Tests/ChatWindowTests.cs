using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using Rmb.Bridge.Connect;
using Rmb.Bridge.Presentation;
using Rmb.Bridge.Tray.Views;
using Rmb.Host.App.Views;
using Rmb.Host.Control;
using Rmb.Host.Core;
using Rmb.Host.Presentation;
using Rmb.RelayClient;
using Rmb.Tunnel;
using Rmb.Ui.Theme;

namespace Rmb.Ui.Tests;

/// <summary>FS §3.8 and §8: the Chat page in RemoteHelp and the chat parts of the Bridge window. Contract M3j-C1 §6.3, §7.4.</summary>
public sealed class ChatWindowTests
{
    private static readonly ConnectedDevice Anna = new("0123456789abcdef0123456789abcdef", "Anna's laptop");
    private static readonly DateTimeOffset At = new(2026, 12, 7, 14, 2, 0, TimeSpan.FromHours(1));

    private static readonly ChatEntry[] Entries =
    [
        new("a1", At, ChatFrom.Ai, ChatKind.Message, "I'm going to tidy Downloads.", ChatState.Shown),
        new("o1", At.AddMinutes(1), ChatFrom.Owner, ChatKind.Message, "Keep the photos.", ChatState.Seen),
        new("q1", At.AddMinutes(2), ChatFrom.Ai, ChatKind.Question, "Can I delete the 3 copies of holiday.zip?", ChatState.Open)
        {
            Choices = ["Yes, delete them", "No, keep them"],
        },
    ];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void T_CHAT_60_the_chat_page_sits_after_home_shows_the_conversation_and_sends_and_answers(bool dark) => OnSta(() =>
    {
        var engine = new Engine();
        using var chat = new ChatViewModel(engine);
        var window = new MainWindow(new HomeViewModel(engine), new ActivityViewModel(engine), chat);
        try
        {
            WindowFit.Apply(window, new Rect(0, 0, 1093, 582));
            ThemeManager.Apply(window.Resources, dark);
            var content = (FrameworkElement)window.Content;
            Layout(content);

            // Navigation: Home, Chat, Activity, Connected devices, Settings.
            Assert.Equal(
                ["HomeNav", "ChatNav", "ActivityNav", "DevicesNav", "SettingsNav"],
                All<RadioButton>(content, radio => radio.GroupName == "HostPages").Select(radio => radio.Name));
            Assert.Equal("Chat", ((RadioButton)window.FindName("ChatNav")).Content);
            Assert.False(chat.IsVisible);

            ((RadioButton)window.FindName("ChatNav")).IsChecked = true;
            Layout(content);
            Assert.True(chat.IsVisible, "selecting the Chat page didn't tell the view model it is visible");
            var page = Find<FrameworkElement>(content, element => element.Name == "ChatPage");
            Assert.True(page is not null, "ChatNav didn't show a visible ChatPage");

            // The conversation, the open question with one button per choice, the composer and the note.
            Assert.True(HasText(page!, "I'm going to tidy Downloads."), "the AI message isn't shown");
            Assert.True(HasText(page!, "Keep the photos."), "the owner's message isn't shown");
            Assert.True(HasText(page!, "Can I delete the 3 copies of holiday.zip?"), "the question isn't shown");
            Assert.True(HasText(page!, "AI on Anna's laptop · " + At.AddMinutes(2).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)),
                "the question's header isn't shown");
            Assert.True(HasText(page!, ChatViewModel.Note), "the note isn't shown");
            Assert.Null(Find<Hyperlink>(page!));

            Find<Button>(page!, button => Equals(button.Content, "Yes, delete them"))!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.Equal((Anna.DeviceId, "q1", "Yes, delete them"), engine.Answered.Single());
            Assert.NotNull(Find<Button>(page!, button => Equals(button.Content, "No, keep them")));

            chat.Draft = "Please stop at 5.";
            Layout(content);
            Find<Button>(page!, button => Equals(button.Content, "Send"))!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.Equal((Anna.DeviceId, "Please stop at 5."), engine.Sent.Single());
            Assert.Equal("", chat.Draft);

            ((RadioButton)window.FindName("HomeNav")).IsChecked = true;
            Layout(content);
            Assert.False(chat.IsVisible);
            Assert.Null(Find<FrameworkElement>(content, element => element.Name == "ChatPage"));
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void T_CHAT_61_the_bridge_window_has_the_setting_and_chat_buttons_and_the_chat_window_is_read_only(bool dark) => OnSta(() =>
    {
        var profile = Directory.CreateTempSubdirectory("rmb-ui-chat-").FullName;
        var changes = new List<bool>();
        var requested = new List<string>();
        var connector = new AppConnector(UserFolders.UnderProfile(profile), @"C:\RMB\rmb-mcp.exe", @"C:\RMB\data", null, TimeProvider.System);
        var window = new BridgeWindow(
            new PcsViewModel(
            [
                new PcRow("perpc", "Per's PC", "Online") { ChatText = "Chat on", CanOpenChat = true },
                new PcRow("mumpc", "Mum's laptop", "Offline") { CanOpenChat = true },
                new PcRow("bobpc", "Bob's PC", "Online"),
            ]),
            new AddPcViewModel((_, _, _, _) => Task.FromResult(new PairOutcome(true, null))),
            new AppsViewModel(connector),
            new AdvancedViewModel(),
            new ChatSettingViewModel(true, changes.Add));
        PcChatWindow? chatWindow = null;
        try
        {
            WindowFit.Apply(window, new Rect(0, 0, 1093, 582));
            ThemeManager.Apply(window.Resources, dark);
            window.ChatRequested += requested.Add;
            var content = (FrameworkElement)window.Content;
            Layout(content);

            // Each PC row shows ChatText and a Chat button when CanOpenChat; the button asks for that PC's conversation.
            Assert.True(HasText(content, "Chat on"), "the row's chat text isn't shown");
            var chatButtons = All<Button>(content, button => Equals(button.Content, "Chat")).ToList();
            Assert.Equal(2, chatButtons.Count);
            chatButtons[0].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            chatButtons[1].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.Equal(["perpc", "mumpc"], requested);

            // Advanced has the tick box with its help text.
            ((RadioButton)window.FindName("AdvancedNav")).IsChecked = true;
            Layout(content);
            var box = Find<CheckBox>(content, check => Equals(check.Content, ChatSettingViewModel.Label));
            Assert.True(box is not null, "the Chat with PC owners tick box isn't on the Advanced page");
            Assert.True(box!.IsChecked);
            Assert.True(HasText(content, ChatSettingViewModel.Help), "the tick box's help text isn't shown");
            box.IsChecked = false;
            Assert.Equal([false], changes);

            // The PC's conversation: title, every line, read-only text, a Close button, and updates while open.
            chatWindow = new PcChatWindow(new PcChatViewModel("Per's PC", Entries));
            WindowFit.Apply(chatWindow, new Rect(0, 0, 1093, 582));
            ThemeManager.Apply(chatWindow.Resources, dark);
            var chatContent = (FrameworkElement)chatWindow.Content;
            Layout(chatContent);
            Assert.Equal("Chat on Per's PC", chatWindow.Title);
            var hhmm = At.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            Assert.True(HasText(chatContent, "AI · " + hhmm), "the AI line's header isn't shown");
            Assert.True(HasText(chatContent, "I'm going to tidy Downloads."), "the AI line's text isn't shown");
            Assert.True(HasText(chatContent, "Choices: Yes, delete them · No, keep them"), "the question's choices aren't shown");
            Assert.NotNull(Find<Button>(chatContent, button => Equals(button.Content, "Close")));
            Assert.Null(Find<TextBox>(chatContent, text => !text.IsReadOnly));
            Assert.Null(Find<Hyperlink>(chatContent));
            Assert.Equal(["Close"], All<Button>(chatContent, _ => true).Select(button => button.Content as string));

            chatWindow.Update(new PcChatViewModel("Per's PC", [.. Entries, new ChatEntry("o2", At.AddMinutes(3), ChatFrom.Owner, ChatKind.Message, "Thanks", ChatState.Waiting)]));
            Layout(chatContent = (FrameworkElement)chatWindow.Content);
            Assert.True(HasText(chatContent, "Thanks"), "Update didn't show the new line");

            chatWindow.Update(new PcChatViewModel("Per's PC", []));
            Layout(chatContent = (FrameworkElement)chatWindow.Content);
            Assert.True(HasText(chatContent, PcChatViewModel.EmptyText), "an empty conversation doesn't say so");
        }
        finally
        {
            chatWindow?.Close();
            window.Close();
            Directory.Delete(profile, recursive: true);
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void T_CHAT_62_the_timeline_opens_at_the_newest_entry_and_follows_new_ones_unless_the_owner_scrolled_up(bool dark) => OnSta(() =>
    {
        var per = new ConnectedDevice("fedcba9876543210fedcba9876543210", "Per's PC");
        var engine = new Engine(Anna, per);
        engine.Chats[Anna.DeviceId] = [.. Many("a", 14)];
        engine.Chats[per.DeviceId] = [.. Many("p", 14)];
        using var chat = new ChatViewModel(engine);
        var window = new MainWindow(new HomeViewModel(engine), new ActivityViewModel(engine), chat);
        try
        {
            WindowFit.Apply(window, new Rect(0, 0, 960, 516));
            ThemeManager.Apply(window.Resources, dark);
            ((RadioButton)window.FindName("ChatNav")).IsChecked = true;
            var content = (FrameworkElement)window.Content;
            Settle(content, 960, 516);

            var timeline = Timeline(content);
            Assert.True(timeline.ScrollableHeight > 0, "the sample conversation should not fit without scrolling");
            AssertAtEnd(timeline, "when the page opens");

            timeline.ScrollToTop();
            Settle(content, 960, 516);
            chat.SelectedDeviceId = per.DeviceId;
            Settle(content, 960, 516);
            timeline = Timeline(content);
            AssertAtEnd(timeline, "after choosing another AI PC");

            // The owner scrolled up to read: a new entry doesn't move the view.
            timeline.ScrollToTop();
            Settle(content, 960, 516);
            engine.Add(per, new ChatEntry("p-new1", At.AddMinutes(30), ChatFrom.Ai, ChatKind.Message, "Another update.", ChatState.Shown));
            Settle(content, 960, 516);
            Assert.Equal(0, timeline.VerticalOffset);

            // At the newest entry: the view follows new entries.
            timeline.ScrollToEnd();
            Settle(content, 960, 516);
            engine.Add(per, new ChatEntry("p-new2", At.AddMinutes(31), ChatFrom.Ai, ChatKind.Message, "And one more.", ChatState.Shown));
            Settle(content, 960, 516);
            AssertAtEnd(timeline, "after a new entry while the newest entry was showing");
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void T_CHAT_63_tool_call_lines_are_quiet_and_the_reply_box_has_a_hint(bool dark) => OnSta(() =>
    {
        var engine = new Engine();
        engine.Activity.Add(new ActivityEntry(At.AddMinutes(1), Anna.DeviceId, Anna.Name, "files", "read_file",
            """{"path":"C:\\Users\\Per\\Downloads\\notes.txt"}""", "allowed", "policy", "ok", 30));
        using var chat = new ChatViewModel(engine);
        var window = new MainWindow(new HomeViewModel(engine), new ActivityViewModel(engine), chat);
        try
        {
            WindowFit.Apply(window, new Rect(0, 0, 1093, 582));
            ThemeManager.Apply(window.Resources, dark);
            ((RadioButton)window.FindName("ChatNav")).IsChecked = true;
            var content = (FrameworkElement)window.Content;
            Settle(content, 1093, 582);
            var page = Find<FrameworkElement>(content, element => element.Name == "ChatPage")!;

            // A tool call is a small line in supporting text, not a bold accent link.
            var text = chat.Items.Single(item => item.Kind == ChatItemKind.ToolCall).Text;
            Timeline(content).ScrollToTop();
            Settle(content, 1093, 582);
            var line = Find<TextBlock>(page, block => block.Text == text);
            Assert.True(line is not null, "the tool call line isn't shown");
            Assert.Equal(FontWeights.Normal, line!.FontWeight);
            Assert.True(line.FontSize <= 13, $"the tool call line is {line.FontSize} high");
            Assert.Equal(((SolidColorBrush)line.FindResource("OnSurfaceVariant")).Color, Assert.IsType<SolidColorBrush>(line.Foreground).Color);

            // The open question's answer box says what it is for until the owner types.
            Timeline(content).ScrollToEnd();
            Settle(content, 1093, 582);
            const string hint = "Or type your own answer";
            Assert.True(Find<TextBlock>(page, block => block.Text == hint) is not null, "the answer box has no hint");
            var reply = Find<TextBox>(page, box => System.Windows.Automation.AutomationProperties.GetName(box) == hint);
            Assert.True(reply is not null, "the answer box isn't named for screen readers");
            reply!.Text = "Only the newest";
            Settle(content, 1093, 582);
            Assert.Null(Find<TextBlock>(page, block => block.Text == hint));
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void T_WAIT_32_the_chat_page_shows_the_waiting_line_only_while_the_ai_waits(bool dark) => OnSta(() =>
    {
        // FS §3.8 "Waiting for the owner" (DEV-018); contract M3l-C1 §3.
        foreach (var waiting in new[] { true, false })
        {
            var engine = new Engine { Waits = waiting ? [new ChatWait(Anna.DeviceId, At.AddMinutes(28))] : [] };
            using var chat = new ChatViewModel(engine);
            var window = new MainWindow(new HomeViewModel(engine), new ActivityViewModel(engine), chat);
            try
            {
                WindowFit.Apply(window, new Rect(0, 0, 1093, 582));
                ThemeManager.Apply(window.Resources, dark);
                var content = (FrameworkElement)window.Content;
                ((RadioButton)window.FindName("ChatNav")).IsChecked = true;
                Layout(content);
                var page = Find<FrameworkElement>(content, element => element.Name == "ChatPage")!;
                // The window is laid out but never shown, so IsVisible stays false: check Visibility and the arranged height.
                var line = Named<TextBlock>(page, "WaitingLine");
                if (waiting)
                {
                    Assert.True(line.Visibility == Visibility.Visible && line.ActualHeight > 0, "the waiting line isn't shown while the AI waits");
                    Assert.Equal("The AI is waiting for your reply (until 14:30)", line.Text);
                    Assert.True(HasText(page, ChatViewModel.Note), "the note isn't shown with the waiting line");
                }
                else
                {
                    Assert.True(line.Visibility != Visibility.Visible || line.ActualHeight == 0, "the waiting line shows while the AI isn't waiting");
                }
            }
            finally
            {
                window.Close();
            }
        }
    });

    /// <summary>The element with this name below root, visible or not.</summary>
    private static T Named<T>(DependencyObject root, string name)
        where T : FrameworkElement
    {
        var pending = new Stack<DependencyObject>([root]);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (current is T element && element.Name == name)
            {
                return element;
            }

            for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(current); i++)
            {
                pending.Push(System.Windows.Media.VisualTreeHelper.GetChild(current, i));
            }
        }

        throw new Xunit.Sdk.XunitException($"No element named {name}");
    }

    private static IEnumerable<ChatEntry> Many(string prefix, int count) =>
        Enumerable.Range(0, count).Select(index => new ChatEntry(
            $"{prefix}{index}", At.AddMinutes(index), index % 3 == 2 ? ChatFrom.Owner : ChatFrom.Ai, ChatKind.Message,
            $"Message {index}: I'm moving the next batch of old installers into the folder called Old installers.",
            index % 3 == 2 ? ChatState.Seen : ChatState.Shown));

    /// <summary>The conversation's scroll viewer (contract M3j-C1 §6.3: AutomationProperties.Name "Conversation").</summary>
    private static ScrollViewer Timeline(DependencyObject root) =>
        Find<ScrollViewer>(root, viewer => System.Windows.Automation.AutomationProperties.GetName(viewer) == "Conversation")
        ?? throw new Xunit.Sdk.XunitException("no scroll viewer named Conversation on the Chat page");

    private static void AssertAtEnd(ScrollViewer timeline, string when) =>
        Assert.True(timeline.ScrollableHeight - timeline.VerticalOffset < 1,
            $"{when}, the conversation shows offset {timeline.VerticalOffset:0} of {timeline.ScrollableHeight:0} instead of the newest entry");

    /// <summary>Lays the window out and runs what the page queued on the dispatcher, then lays out again.</summary>
    private static void Settle(FrameworkElement content, double width, double height)
    {
        for (var round = 0; round < 3; round++)
        {
            content.Measure(new Size(width - WindowFit.FrameWidth, height - WindowFit.FrameHeight));
            content.Arrange(new Rect(content.DesiredSize));
            content.UpdateLayout();
            var frame = new System.Windows.Threading.DispatcherFrame();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.ContextIdle, () => frame.Continue = false);
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }
    }

    private static void Layout(FrameworkElement content)
    {
        content.Measure(new Size(1093 - WindowFit.FrameWidth, 582 - WindowFit.FrameHeight));
        content.Arrange(new Rect(content.DesiredSize));
        content.UpdateLayout();
    }

    /// <summary>Visible text equal to <paramref name="text"/>, in a text block (also its inlines) or a text box.</summary>
    private static bool HasText(DependencyObject root, string text) =>
        Find<TextBlock>(root, block => block.Text == text) is not null || Find<TextBox>(root, box => box.Text == text) is not null;

    /// <summary>A hyperlink anywhere in a visible text block's inlines.</summary>
    private static Hyperlink? Find<T>(DependencyObject root)
        where T : Hyperlink
    {
        var block = Find<TextBlock>(root, candidate => candidate.Inlines.Any(ContainsLink));
        return block?.Inlines.Select(FirstLink).FirstOrDefault(link => link is not null);

        static bool ContainsLink(Inline inline) => FirstLink(inline) is not null;

        static Hyperlink? FirstLink(Inline inline) => inline switch
        {
            Hyperlink link => link,
            Span span => span.Inlines.Select(FirstLink).FirstOrDefault(link => link is not null),
            _ => null,
        };
    }

    private static T? Find<T>(DependencyObject root, Func<T, bool> match)
        where T : FrameworkElement => All(root, match).FirstOrDefault();

    /// <summary>Visible elements in visual-tree order; collapsed or hidden branches are skipped.</summary>
    private static IEnumerable<T> All<T>(DependencyObject root, Func<T, bool> match)
        where T : FrameworkElement
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is UIElement { Visibility: not Visibility.Visible })
            {
                continue;
            }

            if (child is T element && match(element))
            {
                yield return element;
            }

            foreach (var found in All(child, match))
            {
                yield return found;
            }
        }
    }

    private static void OnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private sealed class Engine : IHostEngine
    {
        public Engine(params ConnectedDevice[] sessions)
        {
            Sessions = sessions.Length == 0 ? [Anna] : sessions;
            Chats[Anna.DeviceId] = [.. Entries];
        }

        public IReadOnlyList<ConnectedDevice> Sessions { get; }

        public Dictionary<string, List<ChatEntry>> Chats { get; } = new(StringComparer.Ordinal);

        public List<ActivityEntry> Activity { get; } = [];

        public List<(string DeviceId, string Text)> Sent { get; } = [];

        public List<(string DeviceId, string QuestionId, string Text)> Answered { get; } = [];

        public IReadOnlyList<ChatWait> Waits { get; init; } = [];

        public HostSnapshot Current => new(true, false, Sessions, null, [], [], 0, false, [])
        {
            ChatDevices = [.. Sessions.Select(device => device.DeviceId)],
            PairedDevices = Sessions,
            ChatWaits = Waits,
        };

        public event Action<HostSnapshot>? Changed
        {
            add { }
            remove { }
        }

        public event Action<ConnectedDevice, ChatEntry>? ChatChanged;

        public void Add(ConnectedDevice device, ChatEntry entry)
        {
            if (!Chats.TryGetValue(device.DeviceId, out var entries))
            {
                Chats[device.DeviceId] = entries = [];
            }

            entries.Add(entry);
            ChatChanged?.Invoke(device, entry);
        }

        public IReadOnlyList<ChatEntry> ReadChat(string deviceId) => Chats.TryGetValue(deviceId, out var entries) ? [.. entries] : [];

        public ChatSendResult SendChat(string deviceId, string text)
        {
            Sent.Add((deviceId, text));
            return new ChatSendResult(true, null, "o9");
        }

        public ChatSendResult AnswerChat(string deviceId, string questionId, string text)
        {
            Answered.Add((deviceId, questionId, text));
            return new ChatSendResult(true, null, "o8");
        }

        public IReadOnlyList<ActivityEntry> ReadActivity() => Activity;

        public Task<PairingCode> CreatePairingCodeAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new PairingCode("48210937", DateTimeOffset.UtcNow.AddMinutes(10)));

        public Task PauseAsync() => Task.CompletedTask;

        public void Resume()
        {
        }

        public Task RemoveDeviceAsync(string deviceId) => Task.CompletedTask;

        public Rmb.Host.Discovery.DiscoveryResult Scan() => new([], []);

        public void Share(string id)
        {
        }

        public void Unshare(string id)
        {
        }

        public int ExportActivity(string path) => 0;

        public void RemoveRule(string id)
        {
        }
    }
}
