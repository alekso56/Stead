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

/// <summary>DEV-011: commands in Activity are readable in full. Contract M3f-C3 §8.</summary>
public sealed class ActivityWindowTests
{
    private const string Folder = @"D:\Projects\Rover 3D";

    private static readonly string LongCommand = string.Join(" | ",
        "Get-ChildItem -Recurse 'D:\\Projects\\Rover 3D\\Assets\\Characters\\Hero Items\\Prefabs and variants' -Filter *.prefab",
        "Where-Object { $_.Length -gt 1MB -and $_.LastWriteTime -gt (Get-Date).AddDays(-30) }",
        "Select-Object FullName, Length, LastWriteTime, @{ Name = 'Folder'; Expression = { Split-Path $_.FullName -Parent } }",
        "Sort-Object Length -Descending",
        "Format-Table -AutoSize -Wrap",
        "Out-String -Width 4096",
        "Set-Content -Path 'D:\\Projects\\Rover 3D\\Reports\\large prefabs changed in the last month.txt' -Encoding utf8");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void T_ACT_02_the_activity_page_shows_whole_commands_with_show_all_folder_and_copy(bool dark) => OnSta(() =>
    {
        var engine = new Engine();
        var activity = new ActivityViewModel(engine);
        activity.Refresh();
        var window = new MainWindow(new HomeViewModel(engine), activity);
        try
        {
            WindowFit.Apply(window, new Rect(0, 0, 1093, 582));
            ThemeManager.Apply(window.Resources, dark);
            ((RadioButton)window.FindName("ActivityNav")).IsChecked = true;
            var content = (FrameworkElement)window.Content;
            Layout(content);

            // The command is real text: whole, wrapping, selectable, never cut with an ellipsis.
            // M3h-C4 §4: the command is shown one step per line.
            var longBox = Find<TextBox>(content, box => box.Text == CommandLayout.Format(LongCommand));
            Assert.True(longBox is not null, "no text box holds the whole long command");
            Assert.True(longBox!.IsReadOnly);
            Assert.Equal(TextWrapping.Wrap, longBox.TextWrapping);
            Assert.NotNull(Find<TextBox>(content, box => box.Text == "Get-Date"));
            Assert.Null(Find<TextBlock>(content, text => text.TextTrimming != TextTrimming.None && text.Text.StartsWith("Get-ChildItem", StringComparison.Ordinal)));

            // Long commands show 4 lines until the owner asks for all of them; short ones have no button.
            Assert.Equal(1, Count<Button>(content, button => Equals(button.Content, "Show all")));
            var collapsed = longBox.ActualHeight;
            Assert.True(collapsed < longBox.FontSize * 1.6 * 4.6, $"collapsed command is {collapsed:0} high");
            Assert.True(collapsed >= longBox.FontSize * 1.1 * 3.9, $"collapsed command shows less than 4 lines ({collapsed:0})");
            Find<Button>(content, button => Equals(button.Content, "Show all"))!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Layout(content);
            Assert.NotNull(Find<Button>(content, button => Equals(button.Content, "Show less")));
            Assert.True(longBox.ActualHeight > collapsed + longBox.FontSize, $"Show all didn't grow the command ({collapsed:0} -> {longBox.ActualHeight:0})");

            Assert.NotNull(Find<TextBlock>(content, text => text.Text == $"in {Folder}"));
            Assert.Equal(1, Count<TextBlock>(content, text => text.Text.StartsWith("in ", StringComparison.Ordinal)));
            Assert.Equal(2, Count<Button>(content, button => System.Windows.Automation.AutomationProperties.GetName(button) == "Copy command"));
        }
        finally
        {
            window.Close();
        }
    });

    private static void Layout(FrameworkElement content)
    {
        content.Measure(new Size(1093 - WindowFit.FrameWidth, 582 - WindowFit.FrameHeight));
        content.Arrange(new Rect(content.DesiredSize));
        content.UpdateLayout();
    }

    private static T? Find<T>(DependencyObject root, Func<T, bool> match)
        where T : FrameworkElement
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T element && element.Visibility == Visibility.Visible && match(element))
            {
                return element;
            }

            if (child is UIElement { Visibility: not Visibility.Visible })
            {
                continue;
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
            if (child is UIElement { Visibility: not Visibility.Visible })
            {
                continue;
            }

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

    private sealed class Engine : IHostEngine
    {
        public HostSnapshot Current { get; } = new(true, false, [], null, [], [], 0, false, []);

        public event Action<HostSnapshot>? Changed
        {
            add { }
            remove { }
        }

        public IReadOnlyList<ActivityEntry> ReadActivity() =>
        [
            new(DateTimeOffset.Now.AddMinutes(-3), "0123456789abcdef0123456789abcdef", "Sam's gaming PC", "terminal", "run_command",
                System.Text.Json.JsonSerializer.Serialize(new { command = LongCommand, workingDirectory = Folder }), "allowed", "owner", "ok", 900),
            new(DateTimeOffset.Now.AddMinutes(-1), "0123456789abcdef0123456789abcdef", "Sam's gaming PC", "terminal", "run_command",
                """{"command":"Get-Date"}""", "allowed", "policy", "ok", 40),
        ];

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
