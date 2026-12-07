using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Extensions.Time.Testing;
using Rmb.Bridge.Connect;
using Rmb.Bridge.Presentation;
using Rmb.Bridge.Tray.Views;
using Rmb.Host.App.Views;
using Rmb.Host.Control;
using Rmb.Host.Core;
using Rmb.Host.Presentation;
using Rmb.RelayClient;
using Rmb.Ui.Theme;

namespace Rmb.Ui.Tests;

/// <summary>N4 on small screens: every window fits the work area and keeps its actions visible. Contract M3e-C1 §2.</summary>
public sealed class WindowFitTests
{
    private const string LongName = "Anna's old laptop in the upstairs office (Windows 10)";
    private const string LongFolder = @"C:\Users\Per\Documents\Projects\Family photos 2019-2026\Holiday in Lofoten\Edited for the album";
    private const string LongCommand =
        """{"command":"Get-ChildItem -Recurse 'C:\\Users\\Per\\Documents\\Projects\\Family photos 2019-2026\\Holiday in Lofoten' | Where-Object { $_.Length -gt 10MB } | Select-Object FullName, Length | Sort-Object Length -Descending | Format-Table -AutoSize | Out-String -Width 4096"}""";

    private static readonly ConnectedDevice Anna = new("0123456789abcdef0123456789abcdef", LongName);

    public static TheoryData<string, double, double> SmallScreens()
    {
        var data = new TheoryData<string, double, double>();
        foreach (var window in WindowNames)
        {
            data.Add(window, 960, 516);
            data.Add(window, 1093, 582);
            data.Add(window, 1280, 688);
        }

        return data;
    }

    public static TheoryData<string> Windows()
    {
        var data = new TheoryData<string>();
        foreach (var window in WindowNames)
        {
            data.Add(window);
        }

        return data;
    }

    private static readonly string[] WindowNames =
    [
        "MainWindow", "FirstRunWindow", "SharingSettingsFirstRun", "SharingSettingsEdit", "ApprovalWindow", "ApprovalWindowOnce",
        "PairRequestWindow", "PairingCodeWindow", "FirstRunCancelDialog", "BannerWindow", "BridgeWindow", "BridgeSetupWindow",
        "MainWindowChat", "BridgeWindowChat", "PcChatWindow",
    ];

    [Fact]
    public void T_FIT_01_apply_limits_the_root_content_to_the_work_area_minus_the_frame() => OnSta(() =>
    {
        var window = new Window { Content = new Grid { Width = 900, Height = 640 } };
        var content = (FrameworkElement)window.Content;

        WindowFit.Apply(window, new Rect(0, 0, 1920, 1040));
        Assert.Equal(1920 - WindowFit.FrameWidth, content.MaxWidth);
        Assert.Equal(1040 - WindowFit.FrameHeight, content.MaxHeight);

        WindowFit.Apply(window, new Rect(62, 0, 960, 516));
        Assert.Equal(944, content.MaxWidth);
        Assert.Equal(476, content.MaxHeight);
        Assert.Equal(16, WindowFit.FrameWidth);
        Assert.Equal(40, WindowFit.FrameHeight);

        content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Assert.Equal(900, content.DesiredSize.Width, 0.5);
        Assert.Equal(476, content.DesiredSize.Height, 0.5);

        Assert.Throws<ArgumentException>(() => WindowFit.Apply(window, new Rect(0, 0, 319, 600)));
        Assert.Throws<ArgumentException>(() => WindowFit.Apply(window, new Rect(0, 0, 800, 239)));
        Assert.Throws<ArgumentException>(() => WindowFit.Apply(new Window { Content = "text only" }, new Rect(0, 0, 1920, 1040)));
        window.Close();
    });

    [Theory]
    [MemberData(nameof(SmallScreens))]
    public void T_FIT_02_windows_fit_small_screens_and_keep_their_actions_visible(string name, double width, double height) => OnSta(() =>
    {
        var (window, pinned, cleanup) = Create(name);
        try
        {
            WindowFit.Apply(window, new Rect(0, 0, width, height));
            ThemeManager.Apply(window.Resources, dark: false);
            var content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
            var limit = new Size(width - WindowFit.FrameWidth, height - WindowFit.FrameHeight);
            content.Measure(limit);
            content.Arrange(new Rect(content.DesiredSize));
            content.UpdateLayout();

            Assert.True(content.DesiredSize.Width <= limit.Width + 0.5, $"{name} is {content.DesiredSize.Width:0} wide; the limit is {limit.Width:0}");
            Assert.True(content.DesiredSize.Height <= limit.Height + 0.5, $"{name} is {content.DesiredSize.Height:0} high; the limit is {limit.Height:0}");
            Assert.True(content.ActualHeight <= limit.Height + 0.5, $"{name} arranged {content.ActualHeight:0} high; the limit is {limit.Height:0}");

            // The root plus its outer margins must fit the window too (T2's change request: margins can push the action row out).
            var outer = new Size(content.ActualWidth + content.Margin.Left + content.Margin.Right, content.ActualHeight + content.Margin.Top + content.Margin.Bottom);
            Assert.True(outer.Width <= limit.Width + 0.5 && outer.Height <= limit.Height + 0.5,
                $"{name} needs {outer.Width:0}x{outer.Height:0} with its margins; the limit is {limit.Width:0}x{limit.Height:0}");

            foreach (var text in pinned)
            {
                var button = FindButton(content, text);
                Assert.True(button is not null, $"{name}: no button '{text}'");
                Assert.True(button!.Visibility == Visibility.Visible, $"{name}: '{text}' is hidden");
                Assert.True(button.ActualWidth > 0 && button.ActualHeight > 0, $"{name}: '{text}' has no size");
                var bounds = button.TransformToAncestor(content).TransformBounds(new Rect(button.RenderSize));
                Assert.True(
                    bounds.Left >= -0.5 && bounds.Top >= -0.5 && bounds.Right <= content.ActualWidth + 0.5 && bounds.Bottom <= content.ActualHeight + 0.5,
                    $"{name}: '{text}' at {bounds} is outside the {content.ActualWidth:0}x{content.ActualHeight:0} window");
                Assert.True(!HasScrollViewerAncestor(button, content), $"{name}: '{text}' scrolls with the content instead of staying pinned");
            }

            // Nothing outside a scrolling area may be cut off: that content would be unreachable (§2.2 rules 2–3).
            var clipped = Clipped(content).ToArray();
            Assert.True(clipped.Length == 0, $"{name} cuts off content that can't scroll:\n" + string.Join("\n", clipped));

            // §2.2 rule 6: the owner sees what they approve without scrolling.
            if (name.StartsWith("ApprovalWindow", StringComparison.Ordinal))
            {
                var details = Find<TextBox>(content, box => System.Windows.Automation.AutomationProperties.GetName(box) == "Requested action details");
                Assert.True(details is not null, $"{name}: no requested-action box");
                var shown = VisibleHeight(details!, content);
                Assert.True(shown >= Math.Min(60, details!.ActualHeight) - 0.5,
                    $"{name}: only {shown:0} of the requested action's {details.ActualHeight:0} are visible without scrolling");
                if (name == "ApprovalWindow")
                {
                    var folder = Find<TextBlock>(content, text => text.Text.Contains(LongFolder, StringComparison.Ordinal));
                    Assert.True(folder is not null && VisibleHeight(folder, content) >= folder.ActualHeight - 0.5, $"{name}: the folder line isn't fully visible");
                }
            }
        }
        finally
        {
            window.Close();
            cleanup();
        }
    });

    [Theory]
    [MemberData(nameof(Windows))]
    public void T_FIT_03_on_a_large_screen_every_window_keeps_its_sketched_size(string name) => OnSta(() =>
    {
        var (window, _, cleanup) = Create(name);
        try
        {
            WindowFit.Apply(window, new Rect(0, 0, 1920, 1040));
            ThemeManager.Apply(window.Resources, dark: false);
            var content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
            content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            content.Arrange(new Rect(content.DesiredSize));
            content.UpdateLayout();

            var (expectedWidth, expectedHeight) = name switch
            {
                "MainWindow" or "FirstRunWindow" or "BridgeWindow" or "MainWindowChat" or "BridgeWindowChat" => (900.0, (double?)640),
                "PcChatWindow" => (560, null),
                "ApprovalWindow" or "ApprovalWindowOnce" => (520, null),
                "PairRequestWindow" or "PairingCodeWindow" or "FirstRunCancelDialog" => (460, null),
                "BannerWindow" => (640, null),
                "SharingSettingsFirstRun" or "SharingSettingsEdit" => (680, null),
                "BridgeSetupWindow" => (400, null),
                _ => throw new ArgumentOutOfRangeException(nameof(name)),
            };
            Assert.Equal(expectedWidth, content.ActualWidth, 1.0);
            if (expectedHeight is { } fixedHeight)
            {
                Assert.Equal(fixedHeight, content.ActualHeight, 1.0);
            }
        }
        finally
        {
            window.Close();
            cleanup();
        }
    });

    private static (Window Window, string[] Pinned, Action Cleanup) Create(string name)
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var engine = new SampleEngine();
        switch (name)
        {
            case "MainWindow":
                return (new MainWindow(new HomeViewModel(engine), new ActivityViewModel(engine)), [], () => { });
            case "MainWindowChat":
            {
                // The Chat page with long messages and an open question with four choices (contract M3j-C1 §6.3).
                var chat = new ChatViewModel(engine) { IsVisible = true };
                var window = new MainWindow(new HomeViewModel(engine), new ActivityViewModel(engine), chat);
                ((RadioButton)window.FindName("ChatNav")).IsChecked = true;
                return (window, ["Send"], chat.Dispose);
            }

            case "BridgeWindowChat":
            {
                var profile = Directory.CreateTempSubdirectory("rmb-ui-fit-").FullName;
                var connector = new AppConnector(UserFolders.UnderProfile(profile), @"C:\RMB\rmb-mcp.exe", @"C:\RMB\data", null, TimeProvider.System);
                const string unavailable = "Chat isn't available: RemoteHelp on this PC is older than 0.3.5, or a server there is named \"chat\".";
                var window = new BridgeWindow(
                    new PcsViewModel(
                    [
                        new PcRow("perpc", "Per's PC", "Online") { ChatText = "Chat on", CanOpenChat = true },
                        new PcRow("annapc", LongName, "Waiting for approval") { ChatText = unavailable, CanOpenChat = true },
                        new PcRow("mumpc", "Mum's laptop", "Offline") { CanOpenChat = true },
                    ]),
                    new AddPcViewModel((_, _, _, _) => Task.FromResult(new PairOutcome(true, null))),
                    new AppsViewModel(connector),
                    new AdvancedViewModel(),
                    new ChatSettingViewModel(true, _ => { }));
                return (window, [], () => Directory.Delete(profile, recursive: true));
            }

            case "PcChatWindow":
                return (new PcChatWindow(new PcChatViewModel(LongName, SampleEngine.ChatEntries)), ["Close"], () => { });
            case "FirstRunWindow":
                return (new FirstRunWindow(new FirstRunViewModel()), ["Cancel", "Next: choose what to share"], () => { });
            case "SharingSettingsFirstRun" or "SharingSettingsEdit":
            {
                var directory = Directory.CreateTempSubdirectory("rmb-ui-fit-").FullName;
                var editing = name == "SharingSettingsEdit";
                var existing = editing
                    ? new Rmb.Host.HostSettings(new Uri("wss://relay.example.org/v1/ws"), LongName, directory, [LongFolder, @"C:\Users\Per\Pictures"])
                    : null;
                var window = (Window)Internal(typeof(MainWindow).Assembly, "Rmb.Host.App.Views.SharingSettingsWindow",
                    directory, null, existing, editing ? new ApprovalRulesViewModel(engine) : null, null, !editing);
                return (window, ["Cancel", editing ? "Save changes" : "Start sharing"], () => Directory.Delete(directory, recursive: true));
            }

            case "ApprovalWindow":
            {
                var approval = new ApprovalViewModel(
                    new ApprovalRequest(new Caller(Anna.DeviceId, Anna.Name), "terminal", "run_command", LongCommand)
                    {
                        Scope = new GrantScope(["Get-ChildItem", "Where-Object", "Select-Object", "Sort-Object", "Format-Table", "Out-String"]),
                        WorkingDirectory = LongFolder,
                    },
                    TimeSpan.FromMinutes(2), clock);
                // M3e-C3: only Deny and Allow once are pinned; the scoped grants may scroll so the command stays visible.
                return (new ApprovalWindow(approval), ["Deny", "Allow once"], () => { });
            }

            case "ApprovalWindowOnce":
            {
                var approval = new ApprovalViewModel(
                    new ApprovalRequest(new Caller(Anna.DeviceId, Anna.Name), "files", "write_file",
                        """{"path":"C:\\Users\\Per\\Documents\\Projects\\Family photos 2019-2026\\notes for the album.txt","content":"x"}""")
                    {
                        // A request without a scope offers only Allow once (T2's change request: the default is the whole tool).
                        Scope = null,
                    },
                    TimeSpan.FromMinutes(2), clock);
                return (new ApprovalWindow(approval), ["Deny", "Allow once"], () => { });
            }

            case "PairRequestWindow" or "PairingCodeWindow":
            {
                var pairing = new PairingViewModel(clock);
                pairing.ShowCode(new PairingCode("48210937", clock.GetUtcNow().AddMinutes(10)));
                _ = pairing.ShowRequestAsync(new PairingRequest(Anna.DeviceId, Anna.Name, "381274"), TimeSpan.FromMinutes(2), CancellationToken.None);
                return name == "PairRequestWindow"
                    ? (new PairRequestWindow(pairing), ["Deny", "Accept"], () => { })
                    : (new PairingCodeWindow(pairing), ["Copy code", "Close"], () => { });
            }

            case "FirstRunCancelDialog":
                return ((Window)Internal(typeof(MainWindow).Assembly, "Rmb.Host.App.Views.FirstRunCancelDialog"),
                    [FirstRunViewModel.CloseAppText, FirstRunViewModel.KeepSettingUpText], () => { });
            case "BannerWindow":
                return (new BannerWindow(new BannerViewModel(engine)), ["Disconnect"], () => { });
            case "BridgeWindow":
            {
                var profile = Directory.CreateTempSubdirectory("rmb-ui-fit-").FullName;
                var connector = new AppConnector(UserFolders.UnderProfile(profile), @"C:\RMB\rmb-mcp.exe", @"C:\RMB\data", null, TimeProvider.System);
                var window = new BridgeWindow(
                    new PcsViewModel([new PcRow("perpc", "Per's PC", "Online"), new PcRow("annapc", LongName, "Waiting for approval"), new PcRow("mumpc", "Mum's laptop", "Offline")]),
                    new AddPcViewModel((_, _, _, _) => Task.FromResult(new PairOutcome(true, null))),
                    new AppsViewModel(connector),
                    new AdvancedViewModel());
                return (window, [], () => Directory.Delete(profile, recursive: true));
            }

            case "BridgeSetupWindow":
            {
                var directory = Directory.CreateTempSubdirectory("rmb-ui-fit-").FullName;
                var setup = new BridgeSetupViewModel(null, LongName);
                var window = (Window)Internal(typeof(BridgeWindow).Assembly, "Rmb.Bridge.Tray.Views.BridgeSetupWindow", setup, directory);
                return (window, [setup.CancelText, setup.SaveText], () => Directory.Delete(directory, recursive: true));
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(name));
        }
    }

    private static object Internal(Assembly assembly, string typeName, params object?[] arguments)
    {
        var type = assembly.GetType(typeName, throwOnError: true)!;
        var constructor = type.GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).Single();
        return constructor.Invoke(arguments);
    }

    private static Button? FindButton(DependencyObject root, string text)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is Button button && Equals(button.Content, text))
            {
                return button;
            }

            if (FindButton(child, text) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    // Text and controls outside any ScrollViewer that got less room than they asked for, or that a containing
    // element cuts off (WPF clips a child to its parent's layout slot). Windows aren't shown in tests, so
    // Visibility is checked instead of IsVisible.
    private static IEnumerable<string> Clipped(FrameworkElement root) => Clipped(root, root, new Rect(root.RenderSize));

    private static T? Find<T>(DependencyObject root, Func<T, bool> match)
        where T : FrameworkElement
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T element && match(element))
            {
                return element;
            }

            if (Find(child, match) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    // Height of the element visible at scroll offset 0: its bounds cut by every ancestor's bounds and layout clip.
    private static double VisibleHeight(FrameworkElement element, FrameworkElement root)
    {
        var visible = element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize));
        for (var current = VisualTreeHelper.GetParent(element); current is FrameworkElement ancestor; current = VisualTreeHelper.GetParent(current))
        {
            var toRoot = ancestor == root ? Transform.Identity : ancestor.TransformToAncestor(root);
            visible = Rect.Intersect(visible, toRoot.TransformBounds(new Rect(ancestor.RenderSize)));
            if (LayoutInformation.GetLayoutClip(ancestor) is { } clip)
            {
                visible = Rect.Intersect(visible, toRoot.TransformBounds(clip.Bounds));
            }

            if (visible.IsEmpty || ancestor == root)
            {
                break;
            }
        }

        return visible.IsEmpty ? 0 : visible.Height;
    }

    private static IEnumerable<string> Clipped(DependencyObject parent, FrameworkElement root, Rect room)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is ScrollViewer || child is UIElement { Visibility: not Visibility.Visible })
            {
                continue;
            }

            var childRoom = room;
            if (child is FrameworkElement element)
            {
                var toRoot = element.TransformToAncestor(root);
                var bounds = toRoot.TransformBounds(new Rect(element.RenderSize));

                // An element arranged in a smaller slot than it needs is cut to that slot (its layout clip).
                var visible = room;
                if (LayoutInformation.GetLayoutClip(element) is { } layoutClip)
                {
                    visible = Rect.Intersect(visible, toRoot.TransformBounds(layoutClip.Bounds));
                    if (visible.IsEmpty)
                    {
                        visible = new Rect(bounds.Location, new Size(0, 0));
                    }
                }

                if (element is TextBlock or Control or Image && element.RenderSize.Width > 0 && element.RenderSize.Height > 0)
                {
                    var wanted = new Size(
                        Math.Max(0, element.DesiredSize.Width - element.Margin.Left - element.Margin.Right),
                        Math.Max(0, element.DesiredSize.Height - element.Margin.Top - element.Margin.Bottom));
                    var inside = bounds.Left >= visible.Left - 1 && bounds.Top >= visible.Top - 1
                        && bounds.Right <= visible.Right + 1 && bounds.Bottom <= visible.Bottom + 1;
                    // A text box scrolls its own text, so only its position counts.
                    var squeezed = element is not TextBoxBase && (wanted.Height > element.RenderSize.Height + 1 || wanted.Width > element.RenderSize.Width + 1);
                    if (!inside || squeezed)
                    {
                        yield return $"{element.GetType().Name} '{Describe(element)}' at {bounds.Left:0},{bounds.Top:0} {bounds.Width:0}x{bounds.Height:0} (wants {wanted.Width:0}x{wanted.Height:0}); visible {visible.Left:0},{visible.Top:0} {visible.Width:0}x{visible.Height:0}";
                        continue;
                    }
                }

                childRoom = Rect.Intersect(visible, bounds);
                if (childRoom.IsEmpty)
                {
                    childRoom = new Rect(bounds.Location, new Size(0, 0));
                }
            }

            foreach (var inner in Clipped(child, root, childRoom))
            {
                yield return inner;
            }
        }
    }

    private static string Describe(FrameworkElement element) => element switch
    {
        TextBlock text => text.Text.Length > 40 ? text.Text[..40] + "…" : text.Text,
        ContentControl { Content: string content } => content,
        _ => element.Name,
    };

    private static bool HasScrollViewerAncestor(DependencyObject element, DependencyObject root)
    {
        for (var current = VisualTreeHelper.GetParent(element); current is not null && current != root; current = VisualTreeHelper.GetParent(current))
        {
            if (current is ScrollViewer)
            {
                return true;
            }
        }

        return false;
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
                // Shut this thread's WPF dispatcher down, or its threads outlive the test run (the runner then exits with 1).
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

    private sealed class SampleEngine : IHostEngine
    {
        public HostSnapshot Current { get; } = new(
            true, false, [Anna], null,
            [
                new SharedItem("files", "files", "Documents, Pictures, Family photos 2019-2026, Holiday in Lofoten · read only", null),
                new SharedItem("terminal", "terminal", "Off · when on, asks you before every command", null),
                new SharedItem("unity-mcp", "configured", "From Claude Desktop, Claude Code", "start the Unity editor first"),
                new SharedItem("blender", "configured", "From Claude Desktop", null),
            ],
            [
                new DiscoveredItem("aaaaaaaaaaaa", "github", ["VS Code", "Cursor"], false, null),
                new DiscoveredItem("bbbbbbbbbbbb", "playwright", ["Claude Code"], false, null),
                new DiscoveredItem("cccccccccccc", "kicad", ["Claude Desktop"], false, null),
            ],
            1, false,
            [
                new ApprovalRule("a1b2c3d4e5f6", Anna.DeviceId, Anna.Name, "terminal", "run_command", "git", DateTimeOffset.UtcNow),
                new ApprovalRule("b1b2c3d4e5f6", Anna.DeviceId, Anna.Name, "files", "write_file", null, DateTimeOffset.UtcNow),
            ])
        {
            ChatDevices = [Anna.DeviceId],
            PairedDevices = [Anna, new ConnectedDevice("fedcba9876543210fedcba9876543210", "Per's other PC")],
        };

        public event Action<HostSnapshot>? Changed;

        public static IReadOnlyList<Rmb.Tunnel.ChatEntry> ChatEntries { get; } =
        [
            new("a1", DateTimeOffset.Now.AddMinutes(-9), Rmb.Tunnel.ChatFrom.Ai, Rmb.Tunnel.ChatKind.Message,
                string.Join(' ', Enumerable.Repeat("I'm going to move the old installers in Downloads into a folder called Old installers.", 6)), Rmb.Tunnel.ChatState.Shown),
            new("o1", DateTimeOffset.Now.AddMinutes(-8), Rmb.Tunnel.ChatFrom.Owner, Rmb.Tunnel.ChatKind.Message,
                "Keep anything from this year. " + LongFolder, Rmb.Tunnel.ChatState.Seen),
            new("o2", DateTimeOffset.Now.AddMinutes(-7), Rmb.Tunnel.ChatFrom.Owner, Rmb.Tunnel.ChatKind.Message, "And the photos.", Rmb.Tunnel.ChatState.Waiting),
            new("q1", DateTimeOffset.Now.AddMinutes(-6), Rmb.Tunnel.ChatFrom.Ai, Rmb.Tunnel.ChatKind.Question,
                "Can I delete the 3 copies of holiday.zip in " + LongFolder + "?", Rmb.Tunnel.ChatState.Open)
            {
                Choices = ["Yes, delete them", "No, keep them all", "Keep only the newest", new string('W', 40)],
            },
        ];

        public IReadOnlyList<Rmb.Tunnel.ChatEntry> ReadChat(string deviceId) => deviceId == Anna.DeviceId ? ChatEntries : [];

        public Task<PairingCode> CreatePairingCodeAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new PairingCode("48210937", DateTimeOffset.UtcNow.AddMinutes(10)));

        public Task PauseAsync() => Task.CompletedTask;

        public void Resume() => Changed?.Invoke(Current);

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

        public IReadOnlyList<ActivityEntry> ReadActivity() =>
        [
            new ActivityEntry(DateTimeOffset.UtcNow, Anna.DeviceId, Anna.Name, "terminal", "run_command", LongCommand, "allowed", "owner", "ok", 5),
            new ActivityEntry(DateTimeOffset.UtcNow, Anna.DeviceId, Anna.Name, "files", "read_file", """{"path":"C:\\Users\\Per\\Documents\\budget.xlsx"}""", "allowed", "policy", "ok", 4),
        ];
    }
}
