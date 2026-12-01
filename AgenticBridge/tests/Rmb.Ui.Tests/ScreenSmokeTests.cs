using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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

// One collection for the whole assembly: WPF binding tracing is process-wide, so tests run one at a time.
[assembly: CollectionBehavior(CollectionBehavior.CollectionPerAssembly)]

namespace Rmb.Ui.Tests;

/// <summary>N4, S3, I11: every window loads in both themes at the sketched size without binding errors. Contract M3b-C1 §2.2–§2.3, §3.2, §4.</summary>
public sealed class ScreenSmokeTests
{
    private static readonly ConnectedDevice Anna = new("0123456789abcdef0123456789abcdef", "Anna's laptop");

    public static TheoryData<bool> Themes => new() { false, true };

    [Theory]
    [MemberData(nameof(Themes))]
    public void T_N4_01_host_main_window_renders_at_900_by_640(bool dark) => OnSta(() =>
    {
        var engine = new SampleEngine();
        AssertRenders(new MainWindow(new HomeViewModel(engine), new ActivityViewModel(engine)), dark, 900, 640);
    });

    [Theory]
    [MemberData(nameof(Themes))]
    public void T_N4_01_first_run_window_renders_at_900_by_640(bool dark) => OnSta(() =>
        AssertRenders(new FirstRunWindow(new FirstRunViewModel()), dark, 900, 640));

    [Theory]
    [MemberData(nameof(Themes))]
    public void T_N4_01_pairing_windows_render_460_wide(bool dark) => OnSta(() =>
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var pairing = new PairingViewModel(clock);
        pairing.ShowCode(new PairingCode("48210937", clock.GetUtcNow().AddMinutes(10)));
        _ = pairing.ShowRequestAsync(new PairingRequest(Anna.DeviceId, Anna.Name, "381274"), TimeSpan.FromMinutes(2), CancellationToken.None);
        AssertRenders(new PairingCodeWindow(pairing), dark, 460, null);
        AssertRenders(new PairRequestWindow(pairing), dark, 460, null);
    });

    [Theory]
    [MemberData(nameof(Themes))]
    public void T_N4_01_approval_window_renders_520_wide(bool dark) => OnSta(() =>
    {
        var approval = new ApprovalViewModel(
            new ApprovalRequest(new Caller(Anna.DeviceId, Anna.Name), "terminal", "run_command", """{"command":"Get-ChildItem"}""")
            {
                Scope = new GrantScope(["Get-ChildItem"]),
            },
            TimeSpan.FromMinutes(2), new FakeTimeProvider(DateTimeOffset.UtcNow));
        AssertRenders(new ApprovalWindow(approval), dark, 520, null);
    });

    [Theory]
    [MemberData(nameof(Themes))]
    public void T_S3_03_banner_window_renders_640_wide(bool dark) => OnSta(() =>
    {
        var engine = new SampleEngine();
        AssertRenders(new BannerWindow(new BannerViewModel(engine)), dark, 640, null);
    });

    [Theory]
    [MemberData(nameof(Themes))]
    public void T_N4_01_bridge_window_renders_at_900_by_640(bool dark) => OnSta(() =>
    {
        var profile = System.IO.Directory.CreateTempSubdirectory("rmb-ui-").FullName;
        try
        {
            var connector = new AppConnector(UserFolders.UnderProfile(profile), @"C:\RMB\rmb-mcp.exe", @"C:\RMB\data", null, TimeProvider.System);
            var window = new BridgeWindow(
                new PcsViewModel([new PcRow("perpc", "Per's PC", "Online")]),
                new AddPcViewModel((_, _, _, _) => Task.FromResult(new PairOutcome(true, null))),
                new AppsViewModel(connector),
                new AdvancedViewModel());
            AssertRenders(window, dark, 900, 640);
        }
        finally
        {
            System.IO.Directory.Delete(profile, recursive: true);
        }
    });

    [Fact]
    public void T_N4_02_every_theme_key_has_the_sketched_value_in_both_themes() => OnSta(() =>
    {
        var light = new ResourceDictionary();
        var dark = new ResourceDictionary();
        ThemeManager.Apply(light, dark: false);
        ThemeManager.Apply(dark, dark: true);

        (string Key, string Light, string Dark)[] brushes =
        [
            ("Surface", "#F6F7F9", "#111318"), ("SurfaceContainerLowest", "#FFFFFF", "#1A1D24"), ("SurfaceContainerLow", "#F0F2F6", "#20242C"),
            ("OnSurface", "#1D2938", "#E3E6EC"), ("OnSurfaceVariant", "#556072", "#A9B1BF"), ("Outline", "#7A8496", "#8C95A5"),
            ("OutlineVariant", "#E2E6EC", "#343A46"), ("Primary", "#2858D6", "#A9C1FF"), ("OnPrimary", "#FFFFFF", "#0B2A7A"),
            ("PrimaryContainer", "#E3EAFF", "#1F3C8F"), ("OnPrimaryContainer", "#0E2A78", "#DCE5FF"), ("SecondaryContainer", "#E6E9F0", "#2A2F3A"),
            ("OnSecondaryContainer", "#2B3546", "#D7DCE6"), ("Success", "#1E6B4F", "#7FD3AE"), ("SuccessContainer", "#DDF3EA", "#12382A"),
            ("Warning", "#7A4A00", "#FFC56B"), ("WarningContainer", "#FFE9C7", "#4A3300"), ("Error", "#A3241C", "#FFB4AB"),
            ("ErrorContainer", "#FBE3E0", "#5C1A15"), ("Focus", "#94B5FF", "#5B7FE0"),
        ];
        foreach (var (key, lightHex, darkHex) in brushes)
        {
            Assert.Equal(lightHex, Hex(light, key));
            Assert.Equal(darkHex, Hex(dark, key));
        }

        Assert.Equal(new CornerRadius(8), light["CornerSmall"]);
        Assert.Equal(new CornerRadius(12), light["CornerMedium"]);
        Assert.Equal(new CornerRadius(28), light["CornerExtraLarge"]);
        Assert.Equal(new CornerRadius(20), light["CornerFull"]);
    });

    private static string Hex(ResourceDictionary dictionary, string key)
    {
        var brush = Assert.IsType<SolidColorBrush>(dictionary[key], exactMatch: false);
        return $"#{brush.Color.R:X2}{brush.Color.G:X2}{brush.Color.B:X2}";
    }

    private static void AssertRenders(Window window, bool dark, double width, double? height)
    {
        var errors = new BindingErrorListener();
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        PresentationTraceSources.DataBindingSource.Listeners.Add(errors);
        try
        {
            // A large screen, so the sizes don't depend on the test PC's screen (contract M3e-C1 §3).
            WindowFit.Apply(window, new Rect(0, 0, 1920, 1040));
            ThemeManager.Apply(window.Resources, dark);
            var content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
            content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            content.Arrange(new Rect(content.DesiredSize));
            content.UpdateLayout();

            Assert.Equal(width, content.ActualWidth, 1.0);
            if (height is { } expectedHeight)
            {
                Assert.Equal(expectedHeight, content.ActualHeight, 1.0);
            }

            Assert.True(content.ActualHeight > 40, $"Content height {content.ActualHeight}");
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(content);
            var pixels = new int[bitmap.PixelWidth * bitmap.PixelHeight];
            bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
            Assert.True(pixels.Distinct().Take(3).Count() >= 3, "The window rendered almost nothing");
            Assert.True(errors.Messages.Count == 0, "Binding errors:\n" + string.Join("\n", errors.Messages));
        }
        finally
        {
            PresentationTraceSources.DataBindingSource.Listeners.Remove(errors);
            window.Close();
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

    private sealed class SampleEngine : IHostEngine
    {
        public HostSnapshot Current { get; } = new(
            true, false, [Anna], null,
            [new SharedItem("files", "files", "Documents, Pictures · read only", null), new SharedItem("terminal", "terminal", "Off", null)],
            [new DiscoveredItem("aaaaaaaaaaaa", "unity-mcp", ["Claude Desktop"], false, null)],
            0, false, [new ApprovalRule("a1b2c3d4e5f6", Anna.DeviceId, Anna.Name, "terminal", "run_command", "git", DateTimeOffset.UtcNow)]);

        public event Action<HostSnapshot>? Changed;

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
            [new ActivityEntry(DateTimeOffset.UtcNow, Anna.DeviceId, Anna.Name, "terminal", "run_command", """{"command":"dir"}""", "allowed", "owner", "ok", 5)];
    }
}
