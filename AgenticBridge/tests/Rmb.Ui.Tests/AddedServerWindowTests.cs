using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Rmb.Host.App.Views;
using Rmb.Host.Control;
using Rmb.Host.Core;
using Rmb.Host.Presentation;
using Rmb.RelayClient;
using Rmb.Ui.Theme;

namespace Rmb.Ui.Tests;

/// <summary>DEV-008 and DEV-010 screens: the Add a server window and Home. Contract M3f-C1 §7.</summary>
public sealed class AddedServerWindowTests
{
    private const string LongProgram = @"C:\Users\Per\AppData\Local\Programs\Unity MCP for the family laptop\bin\uvx.exe";
    private const string LongFolder = @"C:\Users\Per\Documents\Projects\Family photos 2019-2026\Holiday in Lofoten\Edited for the album";

    private static readonly ServerProbe Probe = new(path => path == LongProgram, path => path == LongFolder, _ => null);

    public static TheoryData<string, double, double, bool> Cases()
    {
        var data = new TheoryData<string, double, double, bool>();
        foreach (var name in new[] { "Add", "AddAddressWithError", "EditMoreOptions", "EditConfirmRemove" })
        {
            foreach (var (width, height) in new[] { (960.0, 516.0), (1093.0, 582.0), (1920.0, 1040.0) })
            {
                data.Add(name, width, height, false);
                data.Add(name, width, height, true);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void T_ADD_50_the_add_server_window_fits_and_keeps_its_buttons_and_warning_visible(string name, double width, double height, bool dark) => OnSta(() =>
    {
        var (model, pinned) = Create(name);
        var window = new AddServerWindow(model);
        try
        {
            WindowFit.Apply(window, new Rect(0, 0, width, height));
            ThemeManager.Apply(window.Resources, dark);
            var content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
            var limit = new Size(width - WindowFit.FrameWidth, height - WindowFit.FrameHeight);
            content.Measure(limit);
            content.Arrange(new Rect(content.DesiredSize));
            content.UpdateLayout();

            var outer = new Size(content.ActualWidth + content.Margin.Left + content.Margin.Right, content.ActualHeight + content.Margin.Top + content.Margin.Bottom);
            Assert.True(outer.Width <= limit.Width + 0.5 && outer.Height <= limit.Height + 0.5,
                $"{name} needs {outer.Width:0}x{outer.Height:0}; the limit is {limit.Width:0}x{limit.Height:0}");

            foreach (var text in pinned)
            {
                var button = FindButton(content, text);
                Assert.True(button is not null, $"{name}: no button '{text}'");
                Assert.True(button!.Visibility == Visibility.Visible && button.ActualWidth > 0 && button.ActualHeight > 0, $"{name}: '{text}' is not shown");
                var bounds = button.TransformToAncestor(content).TransformBounds(new Rect(button.RenderSize));
                Assert.True(bounds.Left >= -0.5 && bounds.Top >= -0.5 && bounds.Right <= content.ActualWidth + 0.5 && bounds.Bottom <= content.ActualHeight + 0.5,
                    $"{name}: '{text}' at {bounds} is outside the window");
                Assert.True(!HasScrollViewerAncestor(button, content), $"{name}: '{text}' scrolls with the content instead of staying pinned");
            }

            if (name != "EditConfirmRemove")
            {
                var warning = Find<TextBlock>(content, text => text.Text == model.Warning);
                Assert.True(warning is not null && !HasScrollViewerAncestor(warning, content), $"{name}: the warning isn't pinned above the buttons");
            }

            if (name == "AddAddressWithError")
            {
                Assert.NotNull(Find<TextBlock>(content, text => text.Text.StartsWith("Only servers on this PC can be shared.", StringComparison.Ordinal)));
                var submit = FindButton(content, "Add and share")!;
                Assert.False(submit.IsEnabled);
            }

            if (name == "EditMoreOptions")
            {
                // Variable values stay hidden on screen.
                Assert.Null(Find<TextBlock>(content, text => text.Text.Contains("secret-value", StringComparison.Ordinal)));
                Assert.Null(Find<TextBox>(content, box => box.Text.Contains("secret-value", StringComparison.Ordinal)));
            }

            var clipped = Clipped(content).ToArray();
            Assert.True(clipped.Length == 0, $"{name} cuts off content that can't scroll:\n" + string.Join("\n", clipped));
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void T_ADD_51_home_shows_added_servers_the_add_row_and_the_ai_tick_box() => OnSta(() =>
    {
        var engine = new Engine();
        var home = new HomeViewModel(engine);
        var requests = new List<bool>();
        home.SetTerminalRequested += _ => Task.CompletedTask;
        home.SetAiCanAddServersRequested += on =>
        {
            requests.Add(on);
            return Task.CompletedTask;
        };
        var window = new MainWindow(home, new ActivityViewModel(engine));
        try
        {
            WindowFit.Apply(window, new Rect(0, 0, 1093, 582));
            ThemeManager.Apply(window.Resources, dark: false);
            var content = (FrameworkElement)window.Content;
            content.Measure(new Size(1093 - WindowFit.FrameWidth, 582 - WindowFit.FrameHeight));
            content.Arrange(new Rect(content.DesiredSize));
            content.UpdateLayout();

            Assert.NotNull(FindButton(content, "Add a server"));
            // The tick box shows the engine's state and its hint, and ticking it reaches the view model (M3f-C3: the
            // first build bound it to the window's empty DataContext, so it showed unticked and did nothing).
            var aiBox = Find<CheckBox>(content, box => Equals(box.Content, "Let the AI add servers"));
            Assert.True(aiBox is not null, "no AI tick box");
            Assert.True(aiBox!.IsEnabled);
            Assert.True(aiBox.IsChecked == true, "the AI tick box doesn't show that the AI may add servers");
            Assert.NotNull(Find<TextBlock>(content, text => text.Text == "It asks you before it adds, changes or removes one."));
            Assert.True(aiBox.Command is not null && aiBox.Command.CanExecute(aiBox.CommandParameter), "the AI tick box has no working command");
            aiBox.Command.Execute(aiBox.CommandParameter);
            Assert.Equal([false], requests);
            Assert.NotNull(Find<TextBlock>(content, text => text.Text == "Added by AI · Anna's laptop · Shared"));
            Assert.NotNull(Find<TextBlock>(content, text => text.Text == "Added by you · Not available: start the Unity editor first"));
            Assert.Equal(2, CountButtons(content, "Edit"));
        }
        finally
        {
            window.Close();
        }
    });

    private static (AddServerViewModel Model, string[] Pinned) Create(string name)
    {
        var engine = new Engine();
        switch (name)
        {
            case "Add":
            {
                var model = new AddServerViewModel(engine, null, Probe) { Name = "unity-for-the-family-laptop-2026", Program = LongProgram };
                return (model, ["Cancel", "Add and share"]);
            }

            case "AddAddressWithError":
            {
                var model = new AddServerViewModel(engine, null, Probe) { Name = "unity-http", Kind = ServerKind.Address };
                model.Address = "http://192.168.0.50:8080/mcp/with/a/rather/long/path/for/the/family/laptop";
                return (model, ["Cancel", "Add and share"]);
            }

            case "EditMoreOptions":
                return (new AddServerViewModel(engine, "unity", Probe), ["Cancel", "Save changes", "Remove server"]);

            case "EditConfirmRemove":
            {
                var model = new AddServerViewModel(engine, "unity", Probe);
                model.AskRemove.Execute(null);
                return (model, ["Keep it", "Remove server"]);
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(name));
        }
    }

    private static Button? FindButton(DependencyObject root, string text) =>
        Find<Button>(root, button => Equals(button.Content, text) || button.Content is TextBlock { Text: var shown } && shown == text);

    private static int CountButtons(DependencyObject root, string text)
    {
        var count = 0;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is Button button && Equals(button.Content, text))
            {
                count++;
            }

            count += CountButtons(child, text);
        }

        return count;
    }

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

    // As WindowFitTests (M3e-C3 §2.2 rules 2–3): nothing outside a scrolling area may be cut off.
    private static IEnumerable<string> Clipped(FrameworkElement root) => Clipped(root, root, new Rect(root.RenderSize));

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
                    var squeezed = element is not TextBoxBase && (wanted.Height > element.RenderSize.Height + 1 || wanted.Width > element.RenderSize.Width + 1);
                    if (!inside || squeezed)
                    {
                        yield return $"{element.GetType().Name} '{element.Name}' at {bounds.Left:0},{bounds.Top:0} {bounds.Width:0}x{bounds.Height:0} (wants {wanted.Width:0}x{wanted.Height:0})";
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
        public HostSnapshot Current { get; } = new(
            true, false, [], null,
            [
                new SharedItem("files", "files", "Documents · read only", null),
                new SharedItem("terminal", "terminal", "On", null),
                new SharedItem("unity", "added", "Shared", "start the Unity editor first") { Origin = "owner" },
                new SharedItem("sqlite", "added", "Shared", null) { Origin = "ai", AddedBy = "Anna's laptop" },
            ],
            [], 0, false, [])
        {
            AiCanAddServers = true,
        };

        public event Action<HostSnapshot>? Changed
        {
            add { }
            remove { }
        }

        public ServerDraft? GetServerDraft(string name) => new(name, ServerKind.Program, LongProgram,
            ["--from", "mcpforunityserver==10.3.0", "mcp-for-unity", "--transport", "stdio"], WorkingDirectory: LongFolder,
            Environment: [new("FAL_KEY", "secret-value"), new("UNITY_MCP_PORT_FOR_THE_FAMILY_LAPTOP", "6400")]);

        public ServerChangeResult AddServer(ServerDraft draft) => new(true, []);

        public ServerChangeResult ChangeServer(string name, ServerDraft draft) => new(true, []);

        public ServerChangeResult RemoveServer(string name) => new(true, []);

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

        public IReadOnlyList<ActivityEntry> ReadActivity() => [];

        public void RemoveRule(string id)
        {
        }
    }
}
