using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text.Json;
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

/// <summary>DEV-013: the Activity page stays fast with many entries and gives commands the whole row. Contract M3h-C1 §2 and §3.</summary>
public sealed class ActivityLayoutTests
{
    private const string Folder = @"D:\Projects\Rover 3D";

    private static readonly string LongCommand = string.Join(" | ",
        @"Get-ChildItem -Recurse 'D:\Projects\Rover 3D\Assets\Characters\Hero Items\Prefabs and variants' -Filter *.prefab",
        "Where-Object { $_.Length -gt 1MB -and $_.LastWriteTime -gt (Get-Date).AddDays(-30) }",
        "Select-Object FullName, Length, LastWriteTime",
        "Sort-Object Length -Descending");

    [Fact]
    public void T_ACT_10_three_thousand_entries_show_quickly_with_few_rows_built() => OnSta(() =>
    {
        var engine = new Engine(Many(3000));
        var activity = new ActivityViewModel(engine);
        activity.Refresh();
        var window = new MainWindow(new HomeViewModel(engine), activity);
        try
        {
            WindowFit.Apply(window, new Rect(0, 0, 1920, 1040));
            ThemeManager.Apply(window.Resources, dark: false);
            var content = (FrameworkElement)window.Content;
            Layout(content, 1920, 1040);

            var watch = Stopwatch.StartNew();
            ((RadioButton)window.FindName("ActivityNav")).IsChecked = true;
            Layout(content, 1920, 1040);
            watch.Stop();

            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"The Activity page took {watch.Elapsed.TotalSeconds:0.0} s with 3000 entries");
            var built = Count<ActivityCommandView>(content, _ => true);
            Assert.True(built is > 0 and <= 40, $"{built} command views were built for 3000 entries");

            // The oldest entry is reachable by scrolling.
            var list = Find<ItemsControl>(content, items => ReferenceEquals(items.ItemsSource, activity.Rows));
            Assert.True(list is not null, "no list shows the activity rows");
            var scroller = Find<ScrollViewer>(list!, _ => true);
            Assert.True(scroller is not null, "the list doesn't scroll");
            scroller!.ScrollToEnd();
            Layout(content, 1920, 1040);
            Assert.NotNull(Find<TextBox>(content, box => box.Text == CommandLayout.Format(Command(2999))));
            Assert.True(Count<ActivityCommandView>(content, _ => true) <= 40, "scrolling built every row");
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void T_ACT_10b_the_list_says_loading_while_entries_are_read() => OnSta(() =>
    {
        using var release = new ManualResetEventSlim();
        var engine = new Engine([], release);
        var activity = new ActivityViewModel(engine);
        var window = new MainWindow(new HomeViewModel(engine), activity);
        try
        {
            WindowFit.Apply(window, new Rect(0, 0, 1093, 582));
            ThemeManager.Apply(window.Resources, dark: false);
            ((RadioButton)window.FindName("ActivityNav")).IsChecked = true;
            _ = activity.RefreshAsync();
            var content = (FrameworkElement)window.Content;
            Layout(content, 1093, 582);

            Assert.True(activity.IsLoading);
            Assert.NotNull(Find<TextBlock>(content, text => text.Text == "Loading activity…"));
            Assert.Null(Find<TextBlock>(content, text => text.Text == "No activity matches."));
        }
        finally
        {
            release.Set();
            window.Close();
        }
    });

    [Fact]
    public void T_ACT_12_reused_rows_keep_show_all_right_while_scrolling() => OnSta(() =>
    {
        // Every entry is a long command: rows reused for another long command keep the same height.
        var now = DateTimeOffset.Now;
        var engine = new Engine(Enumerable.Range(0, 300).Select(index => new ActivityEntry(now.AddMinutes(-index), Anna, "Anna's laptop",
            "terminal", "run_command", JsonSerializer.Serialize(new { command = $"{index}: {LongCommand} | {LongCommand}", workingDirectory = Folder }),
            "allowed", "owner", "ok", 40)).ToArray());
        var activity = new ActivityViewModel(engine);
        activity.Refresh();
        var window = new MainWindow(new HomeViewModel(engine), activity);
        try
        {
            WindowFit.Apply(window, new Rect(0, 0, 1093, 582));
            ThemeManager.Apply(window.Resources, dark: false);
            ((RadioButton)window.FindName("ActivityNav")).IsChecked = true;
            var content = (FrameworkElement)window.Content;
            Layout(content, 1093, 582);
            var list = Find<ItemsControl>(content, items => ReferenceEquals(items.ItemsSource, activity.Rows))!;
            var scroller = Find<ScrollViewer>(list, _ => true)!;

            for (var step = 0; step < 30; step++)
            {
                scroller.ScrollToVerticalOffset(scroller.VerticalOffset + 700);
                Layout(content, 1093, 582);

                // Let checks queued after layout run, as the dispatcher does between frames (M3h-C3, T1b's change request).
                Pump();
                Layout(content, 1093, 582);
                var boxes = Boxes(content);
                Assert.True(boxes.Count > 0 && boxes.All(box => box.LineCount > 4), "precondition: every command on screen wraps to more than 4 lines");
                var commands = Count<ActivityCommandView>(content, view => Shown(view, content));
                var showAll = Count<Button>(content, button => Equals(button.Content, "Show all") && Shown(button, content));
                Assert.True(commands > 0 && showAll == commands,
                    $"after scrolling to {scroller.VerticalOffset:0}: {showAll} 'Show all' buttons for {commands} long commands");
            }
        }
        finally
        {
            window.Close();
        }
    });

    public static TheoryData<double, double, bool> Sizes()
    {
        var data = new TheoryData<double, double, bool>();
        foreach (var (width, height) in new[] { (960.0, 516.0), (1093.0, 582.0), (1920.0, 1040.0) })
        {
            data.Add(width, height, false);
            data.Add(width, height, true);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Sizes))]
    public void T_ACT_11_each_entry_is_a_card_with_its_command_in_a_code_block(double width, double height, bool dark) => OnSta(() =>
    {
        var (activity, window) = Open(width, height, dark);
        try
        {
            var content = (FrameworkElement)window.Content;
            var list = Find<ItemsControl>(content, items => ReferenceEquals(items.ItemsSource, activity.Rows));
            Assert.True(list is not null, "no list shows the activity rows");
            Assert.Null(Find<TextBlock>(content, text => text.Text == "Decided by"));

            // The command shows one step per line, in a code block across the card (M3h-C4 §3, §4).
            var command = Find<TextBox>(content, box => box.Text == CommandLayout.Format(LongCommand));
            Assert.True(command is not null, "the laid-out long command isn't shown");
            var rounded = Ancestors(command!, list!).OfType<Border>().Where(border => border.CornerRadius.TopLeft > 0).ToArray();
            Assert.True(rounded.Length >= 2, "the command isn't in a code block inside a card");
            var code = rounded[0];
            var card = rounded[^1];
            Assert.Equal(((SolidColorBrush)window.Resources["SurfaceContainerLow"]).Color, Assert.IsType<SolidColorBrush>(code.Background).Color);
            Assert.True(code.ActualWidth >= 0.8 * list!.ActualWidth, $"the code block is {code.ActualWidth:0} wide in a list {list.ActualWidth:0} wide");

            // Title and result on the first line, time and decision below, then the code block, all in the same card.
            var what = Find<TextBlock>(card, text => text.Text == "Terminal · run a command");
            var result = Find<TextBlock>(card, text => text.Text == "Done");
            var when = Find<TextBlock>(card, text => text.Text.EndsWith(" · You allowed once", StringComparison.Ordinal) && text.Text.Length > 20);
            Assert.True(what is not null && result is not null && when is not null, "the card's title, result or time line is missing");
            Assert.True(Math.Abs(Top(result!, content) - Top(what!, content)) <= 6, "the result isn't on the title line");
            Assert.True(Left(result!, content) > Left(what!, content) + what!.ActualWidth, "the result isn't right of the title");
            Assert.True(Top(when!, content) >= Top(what, content) + what.ActualHeight - 1, "the time line isn't below the title");
            Assert.True(Top(code, content) >= Top(when, content) + when.ActualHeight - 1, "the code block isn't below the time line");
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void T_ACT_13_copy_puts_the_original_command_on_the_clipboard() => OnSta(() =>
    {
        var (_, window) = Open(1093, 582, dark: false);
        try
        {
            var content = (FrameworkElement)window.Content;
            var copy = Find<Button>(content, button => System.Windows.Automation.AutomationProperties.GetName(button) == "Copy command");
            Assert.True(copy is not null, "no Copy button");
            var copied = string.Empty;
            for (var attempt = 0; attempt < 5 && copied != LongCommand; attempt++)
            {
                copy!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                try
                {
                    copied = Clipboard.GetText();
                }
                catch (System.Runtime.InteropServices.ExternalException)
                {
                    Thread.Sleep(100);
                }
            }

            Assert.Equal(LongCommand, copied);
        }
        finally
        {
            window.Close();
        }
    });

    private static (ActivityViewModel Activity, MainWindow Window) Open(double width, double height, bool dark)
    {
        var now = DateTimeOffset.Now;
        var engine = new Engine(
        [
            new(now.AddMinutes(-1), Anna, "Anna's laptop", "terminal", "run_command",
                JsonSerializer.Serialize(new { command = LongCommand, workingDirectory = Folder }), "allowed", "owner", "ok", 900),
            new(now.AddMinutes(-2), Anna, "Anna's laptop", "terminal", "run_command",
                JsonSerializer.Serialize(new { command = "Get-Date", workingDirectory = Folder }), "allowed", "mode", "ok", 40),
        ]);
        var activity = new ActivityViewModel(engine);
        activity.Refresh();
        var window = new MainWindow(new HomeViewModel(engine), activity);
        WindowFit.Apply(window, new Rect(0, 0, width, height));
        ThemeManager.Apply(window.Resources, dark);
        ((RadioButton)window.FindName("ActivityNav")).IsChecked = true;
        Layout((FrameworkElement)window.Content, width, height);
        return (activity, window);
    }

    private static IEnumerable<DependencyObject> Ancestors(DependencyObject element, DependencyObject stop)
    {
        for (var current = VisualTreeHelper.GetParent(element); current is not null && current != stop; current = VisualTreeHelper.GetParent(current))
        {
            yield return current;
        }
    }

    private const string Anna = "0123456789abcdef0123456789abcdef";

    private static string Command(int index) => $@"Get-ChildItem 'D:\Projects\Rover 3D\Assets' -Filter *.prefab | Where-Object {{ $_.Length -gt {index} }}";

    private static ActivityEntry[] Many(int count)
    {
        var now = DateTimeOffset.Now;
        return Enumerable.Range(0, count).Select(index => index % 3 == 0 || index == count - 1
            ? new ActivityEntry(now.AddMinutes(-index), Anna, "Anna's laptop", "terminal", "run_command",
                JsonSerializer.Serialize(new { command = Command(index), workingDirectory = Folder }), "allowed", "owner", "ok", 40)
            : new ActivityEntry(now.AddMinutes(-index), Anna, "Anna's laptop", "unitymcp", "manage_gameobject",
                JsonSerializer.Serialize(new { action = "modify", target = $"Avatar/Armature/Hips/Spine/Chest/Neck/Head/Hair_{index}" }),
                "allowed", "policy", "ok", 120)).ToArray();
    }

    private static double Top(FrameworkElement element, FrameworkElement root) => element.TransformToAncestor(root).Transform(new Point(0, 0)).Y;

    private static double Left(FrameworkElement element, FrameworkElement root) => element.TransformToAncestor(root).Transform(new Point(0, 0)).X;

    private static void Pump()
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,
            new Action(() => frame.Continue = false));
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    private static List<TextBox> Boxes(FrameworkElement content)
    {
        var boxes = new List<TextBox>();
        Collect(content);
        return boxes;

        void Collect(DependencyObject parent)
        {
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            {
                var child = VisualTreeHelper.GetChild(parent, index);
                if (child is TextBox { Name: "CommandText" } box && Shown(box, content))
                {
                    boxes.Add(box);
                }

                Collect(child);
            }
        }
    }

    // Laid out but never shown, so IsVisible stays false: an element counts as shown when it and every parent are Visible.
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

    private static void Layout(FrameworkElement content, double width, double height)
    {
        content.Measure(new Size(width - WindowFit.FrameWidth, height - WindowFit.FrameHeight));
        content.Arrange(new Rect(content.DesiredSize));
        content.UpdateLayout();
    }

    private static T? Find<T>(DependencyObject root, Func<T, bool> match)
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
                return element;
            }

            if (Find(child, match) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static int Count<T>(DependencyObject root, Func<T, bool> match)
        where T : FrameworkElement
    {
        var count = 0;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T element && match(element))
            {
                count++;
            }

            count += Count(child, match);
        }

        return count;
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

    private sealed class Engine(IReadOnlyList<ActivityEntry> entries, ManualResetEventSlim? gate = null) : IHostEngine
    {
        public HostSnapshot Current { get; } = new(true, false, [], null, [new SharedItem("files", "files", "Documents · read only", null)], [], 0, false, []);

        public event Action<HostSnapshot>? Changed
        {
            add { }
            remove { }
        }

        public IReadOnlyList<ActivityEntry> ReadActivity()
        {
            gate?.Wait(TimeSpan.FromSeconds(10));
            return entries;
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

        public void RemoveRule(string id)
        {
        }
    }
}
