using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Rmb.Host.App.Views;
using Rmb.Host.Control;
using Rmb.Host.Core;
using Rmb.Host.Presentation;
using Rmb.RelayClient;
using Rmb.Ui.Theme;

namespace Rmb.Ui.Tests;

/// <summary>DEV-012 screens: Home's Stop button and the tick box in "Choose what to share". Contract M3g-C1 §4.</summary>
public sealed class NoAskWindowTests
{
    private const string StopName = "Stop running commands without asking";
    private const string Folder = @"C:\Users\Per\Documents\Projects\Family photos 2019-2026";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void T_NOASK_50_home_shows_the_mode_with_a_stop_button(bool dark) => OnSta(() =>
    {
        var engine = new Engine(on: true);
        var home = new HomeViewModel(engine);
        home.SetTerminalRequested += _ => Task.CompletedTask;
        home.SetAiCanAddServersRequested += _ => Task.CompletedTask;
        var window = new MainWindow(home, new ActivityViewModel(engine));
        try
        {
            var content = Layout(window, 960, 516, dark);

            Assert.NotNull(Find<TextBlock>(content, text => text.Text == "On · runs commands without asking"));
            var stop = Find<Button>(content, button => AutomationProperties.GetName(button) == StopName);
            Assert.True(stop is not null, "no Stop button");
            Assert.True(Shown(stop!, content) && stop.ActualWidth > 0 && stop.ActualHeight > 0, "the Stop button is not shown");
            Assert.True(Equals(stop.Content, "Stop") || stop.Content is TextBlock { Text: "Stop" }, "the button doesn't say Stop");
            var bounds = stop.TransformToAncestor(content).TransformBounds(new Rect(stop.RenderSize));
            Assert.True(bounds.Left >= -0.5 && bounds.Right <= content.ActualWidth + 0.5, $"Stop at {bounds} is outside the window");

            Assert.True(stop.Command is not null && stop.Command.CanExecute(stop.CommandParameter), "Stop has no working command");
            stop.Command.Execute(stop.CommandParameter);
            content.UpdateLayout();

            Assert.Equal([false], engine.Requests);
            var after = Find<Button>(content, button => AutomationProperties.GetName(button) == StopName);
            Assert.True(after is null || !Shown(after, content), "Stop is still shown after the mode turned off");
            Assert.NotNull(Find<TextBlock>(content, text => text.Text == "On"));
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void T_NOASK_50b_home_has_no_stop_button_while_the_mode_is_off() => OnSta(() =>
    {
        var engine = new Engine(on: false);
        var home = new HomeViewModel(engine);
        var window = new MainWindow(home, new ActivityViewModel(engine));
        try
        {
            var content = Layout(window, 960, 516, dark: false);
            var stop = Find<Button>(content, button => AutomationProperties.GetName(button) == StopName);
            Assert.True(stop is null || !Shown(stop, content), "Stop is shown while the mode is off");
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData("EditTerminalOn", false)]
    [InlineData("EditTerminalOn", true)]
    [InlineData("EditTerminalOff", false)]
    [InlineData("FirstRun", false)]
    public void T_NOASK_51_choose_what_to_share_offers_the_tick_box_with_its_warning(string name, bool dark) => OnSta(() =>
    {
        var directory = Directory.CreateTempSubdirectory("rmb-ui-no-ask-").FullName;
        var engine = new Engine(on: false);
        var existing = name == "FirstRun"
            ? null
            : new Rmb.Host.HostSettings(new Uri("wss://relay.example.org/v1/ws"), "Per's PC", directory, [Folder])
            {
                TerminalEnabled = name == "EditTerminalOn",
                AiCanAddServers = name == "EditTerminalOn",
            };
        var type = typeof(MainWindow).Assembly.GetType("Rmb.Host.App.Views.SharingSettingsWindow", throwOnError: true)!;
        var constructor = type.GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).Single();
        var window = (Window)constructor.Invoke([directory, null, existing, existing is null ? null : new ApprovalRulesViewModel(engine), null, existing is null]);
        var runWithoutAsking = type.GetProperty("RunWithoutAsking", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;
        try
        {
            if (existing is not null)
            {
                runWithoutAsking.SetValue(window, true);
            }

            var content = Layout(window, 960, 516, dark);
            var box = Find<CheckBox>(content, check => Equals(check.Content, "Run commands without asking"));
            var warning = Find<TextBlock>(content, text => text.Text == HomeViewModel.RunWithoutAskingWarning);
            switch (name)
            {
                case "EditTerminalOn":
                    Assert.True(box is not null && Shown(box, content), "no tick box");
                    Assert.True(box!.IsEnabled);
                    Assert.True(box.IsChecked == true);
                    Assert.True(warning is not null && Shown(warning, content), "the warning isn't shown while the box is ticked");
                    Assert.True((bool)runWithoutAsking.GetValue(window)!);
                    break;
                case "EditTerminalOff":
                    Assert.True(box is not null && Shown(box, content), "no tick box");
                    Assert.False(box!.IsEnabled);
                    Assert.False((bool)runWithoutAsking.GetValue(window)!);
                    break;
                default:
                    Assert.True(box is null || !Shown(box, content), "the tick box is shown in first-run setup");
                    Assert.False((bool)runWithoutAsking.GetValue(window)!);
                    break;
            }

            var limit = new Size(960 - WindowFit.FrameWidth, 516 - WindowFit.FrameHeight);
            var outer = new Size(content.ActualWidth + content.Margin.Left + content.Margin.Right, content.ActualHeight + content.Margin.Top + content.Margin.Bottom);
            Assert.True(outer.Width <= limit.Width + 0.5 && outer.Height <= limit.Height + 0.5,
                $"{name} needs {outer.Width:0}x{outer.Height:0}; the limit is {limit.Width:0}x{limit.Height:0}");
        }
        finally
        {
            window.Close();
            Directory.Delete(directory, recursive: true);
        }
    });

    private static FrameworkElement Layout(Window window, double width, double height, bool dark)
    {
        WindowFit.Apply(window, new Rect(0, 0, width, height));
        ThemeManager.Apply(window.Resources, dark);
        var content = (FrameworkElement)window.Content;
        content.Measure(new Size(width - WindowFit.FrameWidth, height - WindowFit.FrameHeight));
        content.Arrange(new Rect(content.DesiredSize));
        content.UpdateLayout();
        return content;
    }

    // The windows are laid out but never shown, so IsVisible stays false (M3g-C2, T1's change request):
    // an element counts as shown when it and every parent up to the window's content are Visible.
    private static bool Shown(FrameworkElement element, FrameworkElement root)
    {
        for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is UIElement { Visibility: not Visibility.Visible })
            {
                return false;
            }

            if (current == root)
            {
                return true;
            }
        }

        return false;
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

    private sealed class Engine(bool on) : IHostEngine
    {
        public List<bool> Requests { get; } = [];

        public HostSnapshot Current { get; private set; } = Snapshot(on);

        public event Action<HostSnapshot>? Changed;

        public bool SetRunWithoutAsking(bool value)
        {
            Requests.Add(value);
            Current = Snapshot(value);
            Changed?.Invoke(Current);
            return value;
        }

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

        private static HostSnapshot Snapshot(bool on) => new(
            true, false, [new ConnectedDevice("0123456789abcdef0123456789abcdef", "Anna's laptop")], null,
            [
                new SharedItem("files", "files", "Family photos 2019-2026 · read only", null),
                new SharedItem("terminal", "terminal", on ? "On · runs commands without asking" : "On", null),
            ],
            [], 0, false, [])
        {
            AiCanAddServers = true,
            RunWithoutAsking = on,
        };
    }
}
