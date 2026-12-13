using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Extensions.Time.Testing;
using Rmb.Host.App.Views;
using Rmb.Host.Control;
using Rmb.Host.Core;
using Rmb.Host.Presentation;
using Rmb.RelayClient;
using Rmb.Tunnel;
using Rmb.Ui.Theme;

namespace Rmb.Ui.Tests;

/// <summary>FS §3.9: the orb on the screen edge and the buttons that orbit out. Contract M3k-C1 §4.</summary>
public sealed class OrbWindowTests
{
    private const string LongName = "Anna's old laptop in the upstairs office (Windows 10)";
    private static readonly ConnectedDevice Anna = new("0123456789abcdef0123456789abcdef", "Anna's laptop");
    private static readonly ConnectedDevice Per = new("fedcba9876543210fedcba9876543210", "Per's PC");
    private static readonly ConnectedDevice Long = new("00112233445566778899aabbccddeeff", LongName);
    private static readonly DateTimeOffset At = new(2026, 12, 8, 14, 0, 0, TimeSpan.FromHours(1));

    private static readonly string[] Hideable = ["ChatButton", "DisconnectButton", "OpenButton", "ChatLabel", "DisconnectLabel", "OpenLabel", "DeviceText"];

    public static TheoryData<bool> Themes => new() { false, true };

    public static TheoryData<OrbEdge, bool> EdgesAndThemes()
    {
        var data = new TheoryData<OrbEdge, bool>();
        foreach (var edge in Enum.GetValues<OrbEdge>())
        {
            data.Add(edge, false);
            data.Add(edge, true);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void T_ORB_30_closed_only_the_orb_shows_on_the_right_edge(bool dark) => OnSta(() =>
    {
        var engine = new Engine(Anna);
        var banner = new BannerViewModel(engine, new FakeTimeProvider(At));
        banner.Close();
        var window = new BannerWindow(banner);
        try
        {
            var workArea = SystemParameters.WorkArea;
            var place = OrbLayout.Default(new OrbRect(workArea.X, workArea.Y, workArea.Width, workArea.Height));
            Assert.Equal(place, PlaceOf(window));
            AssertBounds(OrbLayout.WindowBounds(place), window);

            var content = Layout(window, dark);
            Assert.False(banner.IsOpen);
            Assert.Equal(460, content.ActualWidth, 1.0);
            Assert.Equal(240, content.ActualHeight, 1.0);

            var orb = Named<FrameworkElement>(window, "Orb");
            Assert.True(Shown(orb, content), "The orb is hidden");
            Assert.Equal(52, orb.ActualWidth, 0.5);
            Assert.Equal(52, orb.ActualHeight, 0.5);
            AssertNear(OrbLayout.OrbCentreInWindow(OrbEdge.Right), Centre(orb, content), "orb");
            foreach (var name in Hideable)
            {
                Assert.False(Shown(Named<FrameworkElement>(window, name), content), $"{name} shows while closed");
            }

            Assert.Equal(Visibility.Collapsed, Named<FrameworkElement>(window, "OrbBadge").Visibility);
            Assert.Equal(Visibility.Collapsed, Named<FrameworkElement>(window, "ChatBadge").Visibility);
            AssertRendersSomething(content);
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [MemberData(nameof(Themes))]
    public void T_ORB_31_open_shows_three_named_buttons_with_labels_and_the_devices(bool dark) => OnSta(() =>
    {
        var engine = new Engine(Anna, Per);
        var banner = new BannerViewModel(engine, new FakeTimeProvider(At));
        var window = new BannerWindow(banner);
        var errors = new BindingErrorListener();
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        PresentationTraceSources.DataBindingSource.Listeners.Add(errors);
        try
        {
            if (!banner.IsOpen)
            {
                banner.ToggleOpen();
            }

            Assert.True(banner.IsOpen);
            var content = Layout(window, dark);
            foreach (var name in Hideable)
            {
                Assert.True(Shown(Named<FrameworkElement>(window, name), content), $"{name} is hidden while open");
            }

            var expected = new[] { ("ChatButton", "ChatLabel", "Chat"), ("DisconnectButton", "DisconnectLabel", "Disconnect"), ("OpenButton", "OpenLabel", "Open") };
            foreach (var (buttonName, labelName, text) in expected)
            {
                var button = Named<Button>(window, buttonName);
                Assert.Equal(text, AutomationProperties.GetName(button));
                Assert.Equal(44, button.ActualWidth, 0.5);
                Assert.Equal(44, button.ActualHeight, 0.5);
                Assert.Equal(text, Named<TextBlock>(window, labelName).Text);
            }

            // S3: no button closes or hides the orb; these three are the only ones.
            var buttons = All<Button>(content).Select(button => button.Name).Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(["ChatButton", "DisconnectButton", "OpenButton"], buttons);

            var device = Named<TextBlock>(window, "DeviceText");
            Assert.Equal(banner.Text, device.Text);
            Assert.Contains(Anna.Name, device.Text, StringComparison.Ordinal);
            Assert.Contains(Per.Name, device.Text, StringComparison.Ordinal);
            Assert.Equal(banner.Text, device.ToolTip as string);
            Assert.Equal(TextTrimming.CharacterEllipsis, device.TextTrimming);
            AssertRendersSomething(content);
            Assert.True(errors.Messages.Count == 0, "Binding errors:\n" + string.Join("\n", errors.Messages));

            banner.Close();
            Layout(window, dark);
            foreach (var name in Hideable)
            {
                Assert.False(Shown(Named<FrameworkElement>(window, name), content), $"{name} still shows after Close");
            }
        }
        finally
        {
            PresentationTraceSources.DataBindingSource.Listeners.Remove(errors);
            window.Close();
        }
    });

    [Theory]
    [MemberData(nameof(Themes))]
    public void T_ORB_32_the_orb_and_its_buttons_use_the_theme_colours(bool dark) => OnSta(() =>
    {
        var engine = new Engine(Anna);
        var chat = new ChatViewModel(engine) { IsVisible = false };
        engine.Add(Anna, new ChatEntry("a1", At, ChatFrom.Ai, ChatKind.Message, "Done.", ChatState.Shown));
        var banner = new BannerViewModel(engine, new FakeTimeProvider(At));
        var window = Create(banner, chat, () => { }, () => { });
        try
        {
            var content = Layout(window, dark);
            var orb = Named<FrameworkElement>(window, "Orb");
            AssertColour(window, "SurfaceContainerLowest", BackgroundOf(orb), "orb background");
            if (orb is Border border)
            {
                AssertColour(window, "OutlineVariant", border.BorderBrush, "orb border");
            }

            AssertColour(window, "SecondaryContainer", Named<Button>(window, "ChatButton").Background, "Chat background");
            AssertColour(window, "OnSecondaryContainer", Named<Button>(window, "ChatButton").Foreground, "Chat glyph");
            AssertColour(window, "SecondaryContainer", Named<Button>(window, "OpenButton").Background, "Open background");
            AssertColour(window, "OnSecondaryContainer", Named<Button>(window, "OpenButton").Foreground, "Open glyph");
            AssertColour(window, "ErrorContainer", Named<Button>(window, "DisconnectButton").Background, "Disconnect background");
            AssertColour(window, "Error", Named<Button>(window, "DisconnectButton").Foreground, "Disconnect glyph");
            AssertColour(window, "Primary", BackgroundOf(Named<FrameworkElement>(window, "OrbBadge")), "orb badge");
            AssertColour(window, "Primary", BackgroundOf(Named<FrameworkElement>(window, "ChatBadge")), "Chat badge");
            AssertColour(window, "OnSurface", Named<TextBlock>(window, "DeviceText").Foreground, "device text");

            // The orb's own glyph, dot and badge stay in the half of the orb that is on the screen.
            foreach (var text in All<TextBlock>(orb))
            {
                AssertInside(text, content, "orb glyph");
            }
        }
        finally
        {
            window.Close();
            chat.Dispose();
        }
    });

    [Fact]
    public void T_ORB_33_the_badges_show_the_unread_chat_count_and_hide_at_zero() => OnSta(() =>
    {
        var engine = new Engine(Anna);
        var chat = new ChatViewModel(engine) { IsVisible = false };
        var banner = new BannerViewModel(engine, new FakeTimeProvider(At));
        var window = Create(banner, chat, () => { }, () => { });
        try
        {
            var content = Layout(window, dark: false);
            var orbBadge = Named<FrameworkElement>(window, "OrbBadge");
            var chatBadge = Named<FrameworkElement>(window, "ChatBadge");
            Assert.Equal(Visibility.Collapsed, orbBadge.Visibility);
            Assert.Equal(Visibility.Collapsed, chatBadge.Visibility);

            engine.Add(Anna, new ChatEntry("a1", At, ChatFrom.Ai, ChatKind.Message, "One", ChatState.Shown));
            engine.Add(Anna, new ChatEntry("q1", At, ChatFrom.Ai, ChatKind.Question, "Two?", ChatState.Open));
            Assert.Equal(2, chat.UnreadTotal);
            Layout(window, dark: false);
            Assert.Equal(Visibility.Visible, orbBadge.Visibility);
            Assert.Equal(Visibility.Visible, chatBadge.Visibility);
            Assert.Contains("2", Texts(orbBadge));
            Assert.Contains("2", Texts(chatBadge));
            Assert.True(Shown(orbBadge, content), "The orb's badge is hidden while closed");

            chat.IsVisible = true;
            Assert.Equal(0, chat.UnreadTotal);
            Assert.Equal(Visibility.Collapsed, orbBadge.Visibility);
            Assert.Equal(Visibility.Collapsed, chatBadge.Visibility);
        }
        finally
        {
            window.Close();
            chat.Dispose();
        }
    });

    [Fact]
    public void T_ORB_34_chat_open_and_disconnect_do_what_they_say() => OnSta(() =>
    {
        var engine = new Engine(Anna);
        var banner = new BannerViewModel(engine, new FakeTimeProvider(At));
        var chats = 0;
        var mains = 0;
        var window = Create(banner, null, () => chats++, () => mains++);
        try
        {
            Layout(window, dark: false);
            Open(banner);
            Invoke(Named<Button>(window, "ChatButton"));
            Assert.Equal((1, 0), (chats, mains));
            Assert.False(banner.IsOpen);

            Open(banner);
            Invoke(Named<Button>(window, "OpenButton"));
            Assert.Equal((1, 1), (chats, mains));
            Assert.False(banner.IsOpen);

            Open(banner);
            Assert.Equal(0, engine.Pauses);
            Invoke(Named<Button>(window, "DisconnectButton"));
            Assert.Equal(1, engine.Pauses);
            Assert.Equal((1, 1), (chats, mains));
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [MemberData(nameof(EdgesAndThemes))]
    public void T_ORB_35_each_edge_places_the_window_orb_buttons_labels_and_pill(OrbEdge edge, bool dark) => OnSta(() =>
    {
        var engine = new Engine(Anna, Per, Long);
        var banner = new BannerViewModel(engine, new FakeTimeProvider(At));
        var window = Create(banner, null, () => { }, () => { });
        try
        {
            var place = edge switch
            {
                OrbEdge.Right => new OrbPlace(OrbEdge.Right, 1920, 346),
                OrbEdge.Left => new OrbPlace(OrbEdge.Left, 0, 500),
                _ => new OrbPlace(OrbEdge.Top, 900, 0),
            };
            PlaceAt(window, place);
            Assert.Equal(place, PlaceOf(window));
            var bounds = OrbLayout.WindowBounds(place);
            AssertBounds(bounds, window);

            Open(banner);
            var content = Layout(window, dark);
            Assert.Equal(bounds.Width, content.ActualWidth, 1.0);
            Assert.Equal(bounds.Height, content.ActualHeight, 1.0);

            var centre = OrbLayout.OrbCentreInWindow(edge);
            AssertNear(centre, Centre(Named<FrameworkElement>(window, "Orb"), content), "orb");
            var names = new[] { ("ChatButton", "ChatLabel"), ("DisconnectButton", "DisconnectLabel"), ("OpenButton", "OpenLabel") };
            var offsets = OrbLayout.ButtonOffsets(edge);
            var buttonRects = new List<Rect>();
            for (var index = 0; index < names.Length; index++)
            {
                var button = Named<Button>(window, names[index].Item1);
                AssertNear(new OrbPoint(centre.X + offsets[index].X, centre.Y + offsets[index].Y), Centre(button, content), names[index].Item1);
                var buttonRect = Bounds(button, content);
                buttonRects.Add(buttonRect);

                var label = Named<FrameworkElement>(window, names[index].Item2);
                var labelRect = Bounds(label, content);
                Assert.True(Math.Abs((labelRect.Left + labelRect.Right) / 2 - (buttonRect.Left + buttonRect.Right) / 2) <= 1,
                    $"{names[index].Item2} at {labelRect} is not centred under {buttonRect}");
                Assert.True(labelRect.Top >= buttonRect.Bottom - 1, $"{names[index].Item2} at {labelRect} is not under {buttonRect}");
                AssertInside(label, content, names[index].Item2);
            }

            var device = Named<TextBlock>(window, "DeviceText");
            var deviceRect = Bounds(device, content);
            AssertInside(device, content, "DeviceText");
            Assert.True(device.ActualWidth <= (edge == OrbEdge.Top ? 440 : 290) + 0.5, $"DeviceText is {device.ActualWidth:0} wide");
            switch (edge)
            {
                case OrbEdge.Right:
                    Assert.True(deviceRect.Right <= centre.X - 136 + 0.5, $"DeviceText at {deviceRect} is not beyond the buttons");
                    break;
                case OrbEdge.Left:
                    Assert.True(deviceRect.Left >= centre.X + 136 - 0.5, $"DeviceText at {deviceRect} is not beyond the buttons");
                    break;
                default:
                    Assert.True(deviceRect.Top >= centre.Y + 136 - 0.5, $"DeviceText at {deviceRect} is not beyond the buttons");
                    break;
            }

            foreach (var buttonRect in buttonRects)
            {
                Assert.False(buttonRect.IntersectsWith(deviceRect), $"DeviceText at {deviceRect} covers a button at {buttonRect}");
            }

            AssertRendersSomething(content);
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [MemberData(nameof(EdgesAndThemes))]
    public void T_ORB_36_the_badge_keeps_clear_of_the_logo_and_disconnect_shows_a_leave_glyph(OrbEdge edge, bool dark) => OnSta(() =>
    {
        var engine = new Engine(Anna);
        var chat = new ChatViewModel(engine) { IsVisible = false };
        engine.Add(Anna, new ChatEntry("a1", At, ChatFrom.Ai, ChatKind.Message, "One", ChatState.Shown));
        engine.Add(Anna, new ChatEntry("a2", At, ChatFrom.Ai, ChatKind.Message, "Two", ChatState.Shown));
        var banner = new BannerViewModel(engine, new FakeTimeProvider(At));
        var window = Create(banner, chat, () => { }, () => { });
        try
        {
            PlaceAt(window, edge switch
            {
                OrbEdge.Right => new OrbPlace(OrbEdge.Right, 1920, 346),
                OrbEdge.Left => new OrbPlace(OrbEdge.Left, 0, 500),
                _ => new OrbPlace(OrbEdge.Top, 900, 0),
            });
            banner.Close();
            var content = Layout(window, dark);
            var badge = Named<FrameworkElement>(window, "OrbBadge");
            // M3l-C1 §7: the logo's head replaces the shield glyph.
            Assert.Null(window.FindName("Shield"));
            var logo = Named<Image>(window, "OrbLogo");
            Assert.Equal((20d, 20d), (logo.Width, logo.Height));
            Assert.Equal(54, Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(logo.Source).PixelWidth);
            var shield = (FrameworkElement)logo;
            var dot = Named<FrameworkElement>(window, "OrbDot");
            foreach (var (element, name) in new[] { (badge, "OrbBadge"), (shield, "OrbLogo"), (dot, "OrbDot") })
            {
                Assert.True(Shown(element, content), $"{name} is hidden");
                AssertInside(element, content, name);
            }

            var badgeRect = Bounds(badge, content);
            Assert.False(badgeRect.IntersectsWith(Bounds(shield, content)), $"OrbBadge at {badgeRect} covers the logo at {Bounds(shield, content)}");
            Assert.False(badgeRect.IntersectsWith(Bounds(dot, content)), $"OrbBadge at {badgeRect} covers the dot at {Bounds(dot, content)}");

            // An "X" reads as close or hide, and the orb can't be hidden (S3): Disconnect shows a leave glyph.
            var glyphs = Texts(Named<Button>(window, "DisconnectButton"));
            Assert.Contains("", glyphs);
            Assert.DoesNotContain("", glyphs);
        }
        finally
        {
            window.Close();
            chat.Dispose();
        }
    });

    private static BannerWindow Create(BannerViewModel banner, ChatViewModel? chat, Action openChat, Action openMain)
    {
        Animations(false);
        var constructor = typeof(BannerWindow).GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic, [typeof(BannerViewModel), typeof(ChatViewModel), typeof(Action), typeof(Action)])!;
        return (BannerWindow)constructor.Invoke([banner, chat, openChat, openMain]);
    }

    private static void Animations(bool? on) =>
        typeof(BannerWindow).GetProperty("AnimationsOverride", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, on);

    private static OrbPlace PlaceOf(BannerWindow window) =>
        (OrbPlace)typeof(BannerWindow).GetProperty("Place", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;

    private static void PlaceAt(BannerWindow window, OrbPlace place) =>
        typeof(BannerWindow).GetMethod("PlaceAt", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [place]);

    private static void Open(BannerViewModel banner)
    {
        if (!banner.IsOpen)
        {
            banner.PointerEntered();
        }

        Assert.True(banner.IsOpen);
    }

    private static FrameworkElement Layout(BannerWindow window, bool dark)
    {
        Animations(false);
        ThemeManager.Apply(window.Resources, dark);
        var content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        for (var round = 0; round < 2; round++)
        {
            content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            content.Arrange(new Rect(content.DesiredSize));
            content.UpdateLayout();
            Pump();
        }

        return content;
    }

    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    private static void Invoke(Button button)
    {
        var provider = (IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke);
        provider.Invoke();
        Pump();
    }

    private static T Named<T>(Window window, string name)
        where T : class =>
        Assert.IsAssignableFrom<T>(window.FindName(name) ?? throw new Xunit.Sdk.XunitException($"No element named {name}"));

    private static bool Shown(FrameworkElement element, FrameworkElement root)
    {
        for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is UIElement { Visibility: not Visibility.Visible } or UIElement { Opacity: <= 0 })
            {
                return false;
            }

            if (ReferenceEquals(current, root))
            {
                return true;
            }
        }

        return false;
    }

    private static Rect Bounds(FrameworkElement element, FrameworkElement root) =>
        element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize));

    private static OrbPoint Centre(FrameworkElement element, FrameworkElement root)
    {
        var bounds = Bounds(element, root);
        return new OrbPoint((bounds.Left + bounds.Right) / 2, (bounds.Top + bounds.Bottom) / 2);
    }

    private static void AssertNear(OrbPoint expected, OrbPoint actual, string what) =>
        Assert.True(Math.Abs(expected.X - actual.X) <= 1 && Math.Abs(expected.Y - actual.Y) <= 1,
            $"The {what}'s centre is at ({actual.X:0.#}, {actual.Y:0.#}); expected ({expected.X:0.#}, {expected.Y:0.#})");

    private static void AssertInside(FrameworkElement element, FrameworkElement root, string what)
    {
        var bounds = Bounds(element, root);
        Assert.True(bounds.Left >= -0.5 && bounds.Top >= -0.5 && bounds.Right <= root.ActualWidth + 0.5 && bounds.Bottom <= root.ActualHeight + 0.5,
            $"The {what} at {bounds} is outside the {root.ActualWidth:0}x{root.ActualHeight:0} window");
    }

    private static void AssertBounds(OrbRect expected, Window window)
    {
        Assert.Equal(expected.X, window.Left, 0.5);
        Assert.Equal(expected.Y, window.Top, 0.5);
        Assert.Equal(expected.Width, window.Width, 0.5);
        Assert.Equal(expected.Height, window.Height, 0.5);
    }

    private static Brush? BackgroundOf(FrameworkElement element) => element switch
    {
        Border border => border.Background,
        Panel panel => panel.Background,
        Control control => control.Background,
        Shape shape => shape.Fill,
        _ => null,
    };

    private static void AssertColour(Window window, string key, Brush? actual, string what)
    {
        var expected = Assert.IsType<SolidColorBrush>(window.FindResource(key), exactMatch: false).Color;
        var brush = Assert.IsType<SolidColorBrush>(actual, exactMatch: false);
        Assert.True(expected == brush.Color, $"The {what} is {brush.Color}; the theme's {key} is {expected}");
    }

    private static List<string> Texts(DependencyObject root)
    {
        var texts = new List<string>();
        if (root is TextBlock self)
        {
            texts.Add(self.Text);
        }

        texts.AddRange(All<TextBlock>(root).Select(text => text.Text));
        return texts;
    }

    private static IEnumerable<T> All<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var found in All<T>(child))
            {
                yield return found;
            }
        }
    }

    private static void AssertRendersSomething(FrameworkElement content)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var pixels = new int[bitmap.PixelWidth * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        Assert.True(pixels.Distinct().Take(3).Count() >= 3, "The window rendered almost nothing");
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

    private sealed class BindingErrorListener : TraceListener
    {
        public List<string> Messages { get; } = [];

        public override void Write(string? message)
        {
        }

        public override void WriteLine(string? message)
        {
            if (message is not null)
            {
                Messages.Add(message);
            }
        }
    }

    private sealed class Engine(params ConnectedDevice[] sessions) : IHostEngine
    {
        private readonly Dictionary<string, List<ChatEntry>> _chats = new(StringComparer.Ordinal);

        public HostSnapshot Current => new(true, false, sessions, null, [], [], 0, false, [])
        {
            ChatDevices = [.. sessions.Select(device => device.DeviceId)],
            PairedDevices = sessions,
        };

        public int Pauses { get; private set; }

        public event Action<HostSnapshot>? Changed
        {
            add { }
            remove { }
        }

        public event Action<ConnectedDevice, ChatEntry>? ChatChanged;

        public void Add(ConnectedDevice device, ChatEntry entry)
        {
            if (!_chats.TryGetValue(device.DeviceId, out var entries))
            {
                _chats[device.DeviceId] = entries = [];
            }

            entries.Add(entry);
            ChatChanged?.Invoke(device, entry);
        }

        public IReadOnlyList<ChatEntry> ReadChat(string deviceId) => _chats.TryGetValue(deviceId, out var entries) ? [.. entries] : [];

        public Task<PairingCode> CreatePairingCodeAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new PairingCode("48210937", DateTimeOffset.UtcNow.AddMinutes(10)));

        public Task PauseAsync()
        {
            Pauses++;
            return Task.CompletedTask;
        }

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

        public IReadOnlyList<ActivityEntry> ReadActivity() => [];

        public void RemoveRule(string id)
        {
        }
    }
}
