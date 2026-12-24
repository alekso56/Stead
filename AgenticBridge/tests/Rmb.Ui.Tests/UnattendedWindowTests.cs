using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Rmb.Host.App.Views;
using Rmb.Host.Control;
using Rmb.Host.Core;
using Rmb.Host.Presentation;
using Rmb.RelayClient;
using Rmb.Ui.Theme;

namespace Rmb.Ui.Tests;

/// <summary>DEV-021 screens: "Keep it on until I turn it off" and Home. Contract M3n-C1 §3.1, §3.2.</summary>
public sealed class UnattendedWindowTests
{
    private const string KeepLabel = "Keep it on until I turn it off";
    private const string FilesLabel = "Changes to files";
    private const string Folder = @"C:\Users\Per\Documents\Projects\Family photos 2019-2026";
    private static readonly ConnectedDevice Anna = new("0123456789abcdef0123456789abcdef", "Anna's laptop");
    private static readonly ConnectedDevice Later = new("fedcba9876543210fedcba9876543210", "The new laptop in the office upstairs");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void T_KEEP_50_home_shows_the_mode_stop_the_note_and_devices_that_still_ask(bool dark) => OnSta(() =>
    {
        var engine = new Engine();
        var window = new MainWindow(new HomeViewModel(engine), new ActivityViewModel(engine));
        try
        {
            var content = Layout(window, dark);

            Assert.True(HasText(content, "On · always runs commands without asking"));
            Assert.True(HasText(content, "When you resume, commands run without asking again."), "the note next to Resume isn't shown");
            Assert.True(HasText(content, $"{Later.Name} still asks you"), "the device that still asks isn't shown");
            var include = Find<Button>(content, button => Equals(button.Content, $"Include {Later.Name}") && Shown(button));
            Assert.NotNull(include);
            Assert.True(include.Command.CanExecute(null));
            var stop = Find<Button>(content, button => Equals(button.Content, "Stop") && Shown(button));
            Assert.NotNull(stop);
            foreach (var button in new[] { include, stop })
            {
                var bounds = button.TransformToAncestor(content).TransformBounds(new Rect(button.RenderSize));
                Assert.True(bounds.Left >= -0.5 && bounds.Right <= content.ActualWidth + 0.5, $"{button.Content} at {bounds} is outside the window");
            }

            stop.Command.Execute(null);
            content.UpdateLayout();
            Assert.False(HasText(content, $"{Later.Name} still asks you"));
            Assert.False(HasText(content, "When you resume, commands run without asking again."));
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void T_KEEP_51_the_settings_window_shows_what_is_kept_on(bool dark) => OnSta(() => WithWindow(writable: true, (window, type) =>
    {
        Set(type, window, "RunWithoutAsking", true);
        SetChoices(type, window, ["blender", "unity"], new UnattendedMode([Anna.DeviceId], ["files", "gone", "unity"]));
        var content = Layout(window, dark);

        Assert.True(Box(content, KeepLabel) is { IsChecked: true, IsEnabled: true });
        Assert.True(HasText(content, HomeViewModel.UnattendedHint));
        Assert.False(HasText(content, HomeViewModel.RunWithoutAskingWarning), "the text says it turns off by itself");
        Assert.True(HasText(content, "Also run these without asking:"));
        Assert.True(Box(content, FilesLabel) is { IsChecked: true, IsEnabled: true });
        Assert.True(Box(content, "unity") is { IsChecked: true });
        Assert.True(Box(content, "blender") is { IsChecked: false });
        // Chosen but not shared right now: stays listed, so saving doesn't lose it.
        Assert.True(Box(content, "gone") is { IsChecked: true });
        Assert.Equal(["files", "gone", "unity"], Keep(type, window)!.Order());

        Box(content, "unity")!.IsChecked = false;
        Box(content, "blender")!.IsChecked = true;
        Assert.Equal(["blender", "files", "gone"], Keep(type, window)!.Order());

        // File changes turned off: nothing about files may stay chosen.
        Box(content, "Let the AI ask to change files")!.IsChecked = false;
        content.UpdateLayout();
        Assert.False(Box(content, FilesLabel)!.IsEnabled);
        Assert.Equal(["blender", "gone"], Keep(type, window)!.Order());
    }));

    [Fact]
    public void T_KEEP_52_it_needs_run_without_asking_and_starts_with_nothing_chosen() => OnSta(() => WithWindow(writable: false, (window, type) =>
    {
        SetChoices(type, window, ["unity"], null);
        var content = Layout(window, dark: false);

        Assert.True(Box(content, KeepLabel) is { IsChecked: false, IsEnabled: false });
        Assert.False(HasText(content, "Also run these without asking:"));
        Assert.Null(Keep(type, window));

        Set(type, window, "RunWithoutAsking", true);
        content.UpdateLayout();
        Assert.True(Box(content, KeepLabel) is { IsChecked: false, IsEnabled: true });
        Assert.True(HasText(content, HomeViewModel.RunWithoutAskingWarning));
        Assert.Null(Keep(type, window));

        SetChoices(type, window, ["unity"], new UnattendedMode([Anna.DeviceId], []));
        content.UpdateLayout();
        Assert.True(Box(content, "unity") is { IsChecked: false });
        Assert.True(Box(content, FilesLabel) is { IsChecked: false, IsEnabled: false });
        Assert.Empty(Keep(type, window)!);

        Box(content, "Run commands without asking")!.IsChecked = false;
        content.UpdateLayout();
        Assert.True(Box(content, KeepLabel) is { IsChecked: false, IsEnabled: false });
        Assert.Null(Keep(type, window));
        Assert.False((bool)type.GetProperty("RunWithoutAsking", Any)!.GetValue(window)!);
    }));

    [Fact]
    public void T_KEEP_53_turning_terminal_off_clears_it() => OnSta(() => WithWindow(writable: true, (window, type) =>
    {
        Set(type, window, "RunWithoutAsking", true);
        SetChoices(type, window, ["unity"], new UnattendedMode([Anna.DeviceId], ["unity"]));
        var content = Layout(window, dark: false);
        Assert.NotNull(Keep(type, window));

        Box(content, "Share Terminal")!.IsChecked = false;
        content.UpdateLayout();

        Assert.Null(Keep(type, window));
        Assert.True(Box(content, KeepLabel) is { IsChecked: false, IsEnabled: false });
    }));

    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    private static void WithWindow(bool writable, Action<Window, Type> test)
    {
        var directory = Directory.CreateTempSubdirectory("rmb-ui-keep-").FullName;
        var existing = new Rmb.Host.HostSettings(new Uri("wss://relay.example.org/v1/ws"), "Per's PC", directory, [Folder])
        {
            TerminalEnabled = true,
            FilesWritable = writable,
        };
        var type = typeof(MainWindow).Assembly.GetType("Rmb.Host.App.Views.SharingSettingsWindow", throwOnError: true)!;
        var window = (Window)type.GetConstructors(Any).Single().Invoke([directory, null, existing, null, null, false]);
        try
        {
            test(window, type);
        }
        finally
        {
            window.Close();
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void Set(Type type, Window window, string property, object value) => type.GetProperty(property, Any)!.SetValue(window, value);

    private static void SetChoices(Type type, Window window, IReadOnlyList<string> servers, UnattendedMode? current) =>
        type.GetMethod("SetKeepChoices", Any)!.Invoke(window, [servers, current]);

    private static IReadOnlyList<string>? Keep(Type type, Window window) =>
        (IReadOnlyList<string>?)type.GetProperty("KeepServers", Any)!.GetValue(window);

    private static FrameworkElement Layout(Window window, bool dark)
    {
        WindowFit.Apply(window, new Rect(0, 0, 960, 516));
        ThemeManager.Apply(window.Resources, dark);
        var content = (FrameworkElement)window.Content;
        content.Measure(new Size(960 - WindowFit.FrameWidth, 516 - WindowFit.FrameHeight));
        content.Arrange(new Rect(content.DesiredSize));
        content.UpdateLayout();
        return content;
    }

    private static CheckBox? Box(DependencyObject root, string label) => Find<CheckBox>(root, box => Equals(box.Content, label));

    private static bool HasText(DependencyObject root, string text) => Find<TextBlock>(root, block => block.Text == text && Shown(block)) is not null;

    private static bool Shown(DependencyObject element)
    {
        for (DependencyObject? current = element; current is not null and not Window; current = VisualTreeHelper.GetParent(current))
        {
            if (current is UIElement { Visibility: not Visibility.Visible })
            {
                return false;
            }
        }

        return true;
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
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    private sealed class Engine : IHostEngine
    {
        public HostSnapshot Current { get; private set; } = Snapshot(on: true);

        public event Action<HostSnapshot>? Changed;

        public bool SetRunWithoutAsking(bool on)
        {
            Current = Snapshot(on);
            Changed?.Invoke(Current);
            return on;
        }

        public void IncludeUnattended(string deviceId)
        {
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

        public IReadOnlyList<ActivityEntry> ReadActivity() => [];

        public void RemoveRule(string id)
        {
        }

        private static HostSnapshot Snapshot(bool on) => new(true, true, [], null,
            [
                new SharedItem("files", "files", "Family photos 2019-2026 · read only", null),
                new SharedItem("terminal", "terminal", on ? "On · always runs commands without asking" : "On", null),
            ],
            [], 0, false, [])
        {
            PairedDevices = [Anna, Later],
            RunWithoutAsking = on,
            Unattended = on ? new UnattendedMode([Anna.DeviceId], ["unity"]) : null,
        };
    }
}
