using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Rmb.Bridge.Presentation;
using Rmb.Bridge.Tray.Views;
using Rmb.ChatText;
using Rmb.Host.App.Views;
using Rmb.Host.Control;
using Rmb.Host.Core;
using Rmb.Host.Files;
using Rmb.Host.Presentation;
using Rmb.Images;
using Rmb.RelayClient;
using Rmb.Tunnel;
using Rmb.Ui.Theme;

namespace Rmb.Ui.Tests;

/// <summary>DEV-023: formatted messages, folded tool calls and pictures on screen. Contract M3o-C3 §4.</summary>
public sealed class ChatFormattingWindowTests
{
    private static readonly ConnectedDevice Anna = new("0123456789abcdef0123456789abcdef", "Anna's laptop");
    private static readonly DateTimeOffset At = new(2026, 12, 29, 10, 15, 0, TimeSpan.FromHours(1));
    private const string Picture = @"C:\Shared\screen.png";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void T_FMT_50_a_formatted_message_uses_only_the_themes_looks_and_has_no_links(bool dark) => OnSta(() =>
    {
        var text = new FormattedChatText
        {
            Blocks = ChatMarkdown.Parse("# Result\nThe **build** works, `Panel.cs` is *fixed*, ~~not~~.\n- one\n  - two\n\n> quoted\n\n```\ngit status\n```\n[docs](https://docs.example)\n\n---\n![x](C:\\a.png)"),
        };
        ThemeManager.Apply(text.Resources, dark);
        text.Measure(new Size(400, double.PositiveInfinity));
        text.Arrange(new Rect(text.DesiredSize));
        text.UpdateLayout();

        var shown = string.Join('\n', All<RichTextBox>(text).Select(DocumentText));
        foreach (var expected in new[] { "Result", "The build works, Panel.cs is fixed, not.", "one", "two", "quoted", "git status", "docs (https://docs.example)", @"Picture on the PC: C:\a.png · x" })
        {
            Assert.Contains(expected, shown);
        }

        var runs = All<RichTextBox>(text).SelectMany(box => Inlines(box.Document)).ToArray();
        Assert.Empty(runs.OfType<Hyperlink>());
        Assert.All(All<RichTextBox>(text), box => Assert.True(box.IsReadOnly && !box.IsDocumentEnabled));
        var bold = runs.OfType<Run>().Single(run => run.Text == "build");
        Assert.True(bold.FontWeight.ToOpenTypeWeight() >= 600);
        Assert.Equal(FontStyles.Italic, runs.OfType<Run>().Single(run => run.Text == "fixed").FontStyle);
        Assert.NotEmpty(runs.OfType<Run>().Single(run => run.Text == "not").TextDecorations);
        Assert.Contains("Consolas", runs.OfType<Run>().Single(run => run.Text == "Panel.cs").FontFamily.Source);
        Assert.All(runs.OfType<Run>(), run => Assert.InRange(run.FontSize, 12, 17));
        var allowed = new[] { "OnSurface", "OnSurfaceVariant" }.Select(key => ((SolidColorBrush)text.Resources[key]).Color).ToArray();
        Assert.All(runs.OfType<Run>(), run => Assert.Contains(((SolidColorBrush)run.Foreground).Color, allowed));
        Assert.True(text.ActualHeight > 150, $"only {text.ActualHeight:0} high");
        Assert.True(text.ActualWidth <= 400.5);

        text.Blocks = null;
        Assert.Empty(text.Children);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void T_FMT_51_tool_calls_are_folded_until_clicked(bool dark) => OnSta(() =>
    {
        var engine = new Engine([Message("a1", 0, "**Hello**"), Message("a2", 9, "Bye")],
        [
            Call(1, "git status"), Call(2, "Remove-Item Library -Recurse") with { Decision = "denied", DecidedBy = "owner", Result = "denied" },
            Call(3, "git log"),
        ]);
        WithPage(engine, dark, (page, settle) =>
        {
            Assert.True(HasText(page, "3 actions · Terminal"));
            Assert.True(HasText(page, "10:16–10:18"));
            Assert.False(HasText(page, "Terminal · run a command · git status"), "the calls aren't folded");
            var problem = Find<TextBlock>(page, block => block.Text == "1 denied");
            Assert.NotNull(problem);
            Assert.Equal(((SolidColorBrush)page.FindResource("Error")).Color, ((SolidColorBrush)problem.Foreground).Color);

            Click(Toggle(page, "3 actions · Terminal"));
            settle();
            Assert.True(HasText(page, "Terminal · run a command · git status"));
            Assert.False(HasText(page, "Allowed without asking · Done"), "a call's details aren't folded");

            Click(Toggle(page, "Terminal · run a command · git status"));
            settle();
            Assert.True(HasText(page, "Allowed without asking · Done"));
            Assert.NotNull(Find<TextBox>(page, box => box.Text == "git status" && box.IsReadOnly));
            ActivityEntry? opened = null;
            page.ActivityCallRequested += entry => opened = entry;
            Find<Button>(page, button => Equals(button.Content, "Open in Activity"))!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.Equal(engine.Activity[0], opened);

            Click(Toggle(page, "3 actions · Terminal"));
            settle();
            Assert.False(HasText(page, "Terminal · run a command · git status"));
        });
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void T_FMT_52_a_picture_is_framed_with_its_real_name_and_opens_larger(bool dark) => OnSta(() =>
    {
        var engine = new Engine([Message("a1", 0, $"Look:\n![Approve now]({Picture})")], []) { Pictures = { [Picture] = () => new SharedImage("Screen real.png", ImageKind.Png, Png(900, 600)) } };
        WithPage(engine, dark, (page, settle) =>
        {
            WaitFor(settle, () => Find<Image>(page, _ => true) is not null);
            var image = Find<Image>(page, _ => true)!;
            Assert.True(image.ActualHeight is > 100 and <= 240.5, $"{image.ActualHeight:0} high");
            Assert.Equal(1.5, image.ActualWidth / image.ActualHeight, tolerance: 0.02);
            Assert.True(HasText(page, "Screen real.png · Approve now"), "the real file name isn't under the picture");
            Assert.NotNull(Ancestor<Border>(image, border => border.BorderThickness.Left >= 1));
            var button = Ancestor<Button>(image, _ => true);
            Assert.NotNull(button);
            Assert.Equal("Show Screen real.png larger", AutomationProperties.GetName(button));
            Assert.Equal([Picture], engine.Read);
        });

        var small = new ChatPictureWindow("Screen real.png", Frozen(Png(20, 10)));
        try
        {
            Assert.Equal("Screen real.png", small.Title);
            ThemeManager.Apply(small.Resources, dark);
            var content = (FrameworkElement)small.Content;
            content.Measure(new Size(700, 500));
            content.Arrange(new Rect(content.DesiredSize));
            Assert.True(Find<Image>(content, _ => true)!.ActualWidth <= 20.5, "a small picture is enlarged");
            Assert.NotNull(Find<Button>(content, button => Equals(button.Content, "Close")));
        }
        finally
        {
            small.Close();
        }
    });

    [Fact]
    public void T_FMT_53_a_picture_that_cannot_be_shown_says_why_and_the_rest_still_shows() => OnSta(() =>
    {
        var engine = new Engine(
        [
            Message("a1", 0, $"Before\n![x]({Picture})\nAfter"),
            Message("a2", 1, "![y](C:\\Shared\\damaged.png)"),
            Message("a3", 2, "![z](https://evil.example/pixel.png)"),
        ], [])
        {
            Pictures =
            {
                [Picture] = () => throw new SharedImageException("Picture not found"),
                [@"C:\Shared\damaged.png"] = () => new SharedImage("damaged.png", ImageKind.Png, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2]),
            },
        };
        WithPage(engine, dark: false, (page, settle) =>
        {
            WaitFor(settle, () => HasText(page, $"Picture not found: {Picture}"));
            WaitFor(settle, () => HasText(page, @"This file isn't a picture RemoteHelp can show: C:\Shared\damaged.png"));
            Assert.Null(Find<Image>(page, _ => true));
            var shown = string.Join('\n', All<RichTextBox>(page).Select(DocumentText));
            Assert.Contains("Before", shown);
            Assert.Contains("After", shown);
            Assert.Contains("Picture not loaded: z (https://evil.example/pixel.png)", shown);
            Assert.Equal([Picture, @"C:\Shared\damaged.png"], engine.Read.Order(StringComparer.Ordinal).Reverse());
        });
    });

    [Fact]
    public void T_FMT_54_the_newest_entry_stays_in_view_when_a_picture_appears_and_pictures_are_read_once_a_visit() => OnSta(() =>
    {
        var release = new ManualResetEventSlim();
        var entries = Enumerable.Range(0, 12).Select(index => Message($"m{index}", index, $"Message {index} with some words in it."))
            .Append(Message("p", 13, $"![x]({Picture})")).ToArray();
        var engine = new Engine(entries, [])
        {
            Pictures =
            {
                [Picture] = () =>
                {
                    release.Wait(TimeSpan.FromSeconds(10));
                    return new SharedImage("a.png", ImageKind.Png, Png(400, 400));
                },
            },
        };
        WithPage(engine, dark: false, (page, settle) =>
        {
            var timeline = Find<ScrollViewer>(page, viewer => AutomationProperties.GetName(viewer) == "Conversation")!;
            Assert.True(HasText(page, "Loading picture…"));
            var before = timeline.ExtentHeight;
            release.Set();
            WaitFor(settle, () => Find<Image>(page, _ => true) is not null);
            settle();
            Assert.True(timeline.ExtentHeight > before + 100);
            Assert.True(timeline.ScrollableHeight - timeline.VerticalOffset < 1, "the newest entry left the view");

            timeline.ScrollToTop();
            settle();
            timeline.ScrollToEnd();
            settle();
            WaitFor(settle, () => Find<Image>(page, _ => true) is not null);
            Assert.Single(engine.Read);
        });
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void T_FMT_55_the_bridges_chat_window_formats_the_ais_lines_only(bool dark) => OnSta(() =>
    {
        var window = new PcChatWindow(new PcChatViewModel("Per's PC",
        [
            Message("a1", 0, $"**Done** ![x]({Picture})"),
            new ChatEntry("o1", At.AddMinutes(1), ChatFrom.Owner, ChatKind.Message, "**thanks**", ChatState.Seen),
            Message("a2", 2, "Plain"),
        ]));
        try
        {
            ThemeManager.Apply(window.Resources, dark);
            var content = (FrameworkElement)window.Content;
            content.Measure(new Size(560, 480));
            content.Arrange(new Rect(content.DesiredSize));
            content.UpdateLayout();
            var shown = string.Join('\n', All<RichTextBox>(content).Select(DocumentText));
            Assert.Contains("Done", shown);
            Assert.DoesNotContain("**", shown);
            Assert.Contains($"Picture on the PC: {Picture} · x", shown);
            Assert.Null(Find<Image>(content, _ => true));
            Assert.NotNull(Find<TextBox>(content, box => box.Text == "**thanks**"));
            Assert.NotNull(Find<TextBox>(content, box => box.Text == "Plain"));
        }
        finally
        {
            window.Close();
        }
    });

    private static ChatEntry Message(string id, int minute, string text) => new(id, At.AddMinutes(minute), ChatFrom.Ai, ChatKind.Message, text, ChatState.Shown);

    private static ActivityEntry Call(int minute, string command) => new(
        At.AddMinutes(minute), Anna.DeviceId, Anna.Name, "terminal", "run_command", $$"""{"command":"{{command}}"}""", "allowed", "mode", "ok", 5);

    private static byte[] Png(int width, int height)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, new byte[width * 3 * height], width * 3)));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static BitmapSource Frozen(byte[] bytes)
    {
        var frame = BitmapFrame.Create(new MemoryStream(bytes), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        frame.Freeze();
        return frame;
    }

    private static void WithPage(Engine engine, bool dark, Action<ChatPageView, Action> test)
    {
        using var chat = new ChatViewModel(engine);
        var window = new MainWindow(new HomeViewModel(engine), new ActivityViewModel(engine), chat);
        try
        {
            WindowFit.Apply(window, new Rect(0, 0, 1093, 582));
            ThemeManager.Apply(window.Resources, dark);
            ((RadioButton)window.FindName("ChatNav")).IsChecked = true;
            var content = (FrameworkElement)window.Content;
            void Settle()
            {
                for (var round = 0; round < 3; round++)
                {
                    content.Measure(new Size(1093 - WindowFit.FrameWidth, 582 - WindowFit.FrameHeight));
                    content.Arrange(new Rect(content.DesiredSize));
                    content.UpdateLayout();
                    var frame = new DispatcherFrame();
                    Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => frame.Continue = false);
                    Dispatcher.PushFrame(frame);
                }
            }

            Settle();
            test((ChatPageView)window.FindName("ChatPage"), Settle);
        }
        finally
        {
            window.Close();
        }
    }

    private static void WaitFor(Action settle, Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "it never appeared");
            Thread.Sleep(20);
            settle();
        }
    }

    private static ToggleButton Toggle(DependencyObject root, string name) =>
        Find<ToggleButton>(root, toggle => AutomationProperties.GetName(toggle).StartsWith(name, StringComparison.Ordinal))
        ?? throw new Xunit.Sdk.XunitException($"no line named {name}");

    private static void Click(ToggleButton toggle) => toggle.IsChecked = toggle.IsChecked != true;

    private static string DocumentText(RichTextBox box) => new TextRange(box.Document.ContentStart, box.Document.ContentEnd).Text;

    private static IEnumerable<Inline> Inlines(FlowDocument document)
    {
        for (var pointer = document.ContentStart; pointer is not null && pointer.CompareTo(document.ContentEnd) < 0; pointer = pointer.GetNextContextPosition(LogicalDirection.Forward))
        {
            if (pointer.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.ElementStart
                && pointer.GetAdjacentElement(LogicalDirection.Forward) is Inline inline)
            {
                yield return inline;
            }
        }
    }

    private static bool HasText(DependencyObject root, string text) =>
        Find<TextBlock>(root, block => block.Text == text) is not null || Find<TextBox>(root, box => box.Text == text) is not null;

    private static T? Ancestor<T>(DependencyObject element, Func<T, bool> match)
        where T : DependencyObject
    {
        for (var current = VisualTreeHelper.GetParent(element); current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is T found && match(found))
            {
                return found;
            }
        }

        return null;
    }

    private static T? Find<T>(DependencyObject root, Func<T, bool> match)
        where T : FrameworkElement => All<T>(root).FirstOrDefault(match);

    private static IEnumerable<T> All<T>(DependencyObject root)
        where T : FrameworkElement
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is UIElement { Visibility: not Visibility.Visible })
            {
                continue;
            }

            if (child is T element)
            {
                yield return element;
            }

            foreach (var found in All<T>(child))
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
            // A running WPF app has this on its thread, so what is awaited comes back to the window.
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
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
                Dispatcher.CurrentDispatcher.InvokeShutdown();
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

    private sealed class Engine(ChatEntry[] entries, ActivityEntry[] activity) : IHostEngine
    {
        public ActivityEntry[] Activity { get; } = activity;

        public Dictionary<string, Func<SharedImage>> Pictures { get; } = new(StringComparer.Ordinal);

        public List<string> Read { get; } = [];

        public HostSnapshot Current => new(true, false, [Anna], null, [], [], 0, false, []) { ChatDevices = [Anna.DeviceId], PairedDevices = [Anna] };

        public event Action<HostSnapshot>? Changed { add { } remove { } }

        public IReadOnlyList<ChatEntry> ReadChat(string deviceId) => entries;

        public IReadOnlyList<ActivityEntry> ReadActivity() => Activity;

        public Task<SharedImage> ReadChatPictureAsync(string path, CancellationToken cancellationToken)
        {
            lock (Read)
            {
                Read.Add(path);
            }

            return Task.Run(Pictures[path], cancellationToken);
        }

        public Task<PairingCode> CreatePairingCodeAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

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
