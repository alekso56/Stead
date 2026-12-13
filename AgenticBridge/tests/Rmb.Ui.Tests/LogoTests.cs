using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Rmb.Bridge.Connect;
using Rmb.Bridge.Presentation;
using Rmb.Bridge.Tray.Views;
using Rmb.Host.App.Views;
using Rmb.Host.Control;
using Rmb.Host.Core;
using Rmb.Host.Presentation;
using Rmb.RelayClient;
using Rmb.Ui.Theme;
using Color = System.Drawing.Color;
using MediaColor = System.Windows.Media.Color;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace Rmb.Ui.Tests;

/// <summary>FS §3.10 the logo (DEV-019, R21, S3). Contract M3l-C1 §5–§7.</summary>
public sealed class LogoTests
{
    private static readonly int[] IconSizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];

    [Fact]
    public void T_LOGO_01_both_exes_carry_the_same_logo_with_every_size()
    {
        var host = ReadIcon(Path.Combine(AppContext.BaseDirectory, "RemoteHelp.exe"));
        var bridge = ReadIcon(Path.Combine(AppContext.BaseDirectory, "Rmb.Bridge.Tray.exe"));

        Assert.Equal(IconSizes, host.Select(image => image.Size));
        Assert.All(host, image => Assert.Equal(32, image.BitCount));
        Assert.Equal(host.Select(image => image.Size), bridge.Select(image => image.Size));
        for (var i = 0; i < host.Count; i++)
        {
            Assert.True(host[i].Data.AsSpan().SequenceEqual(bridge[i].Data), $"the {host[i].Size} px images differ between the exes");
        }
    }

    [Fact]
    public void T_LOGO_02_the_head_is_54_pixels_and_loads_both_ways() => OnSta(() =>
    {
        Assert.Equal(54, Logo.HeadPixels);
        using (var stream = Logo.OpenHead())
        using (var head = new Bitmap(stream))
        {
            Assert.Equal((54, 54), (head.Width, head.Height));
            Assert.Equal(0, head.GetPixel(0, 0).A);
            Assert.Equal(255, head.GetPixel(27, 10).A);
        }

        var image = new BitmapImage(Logo.HeadUri);
        Assert.Equal((54, 54), (image.PixelWidth, image.PixelHeight));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void T_LOGO_03_the_tray_shows_the_head_with_a_badge_for_each_state(bool dark) => OnSta(() =>
    {
        var theme = Theme(dark);
        using var ready = DrawHost(TrayState.Ready, theme);
        using var connected = DrawHost(TrayState.Connected, theme);
        using var waiting = DrawHost(TrayState.WaitingForYou, theme);
        using var paused = DrawHost(TrayState.NotSharing, theme);

        foreach (var bitmap in new[] { ready, connected, waiting, paused })
        {
            Assert.Equal((32, 32), (bitmap.Width, bitmap.Height));
        }

        // Ready: the head alone, plainly visible.
        Assert.True(Opaque(ready) >= 300, $"the ready icon has only {Opaque(ready)} opaque pixels");

        // Each badge: its colour at (21, 21), a transparent gap at (24, 15), and the head unchanged outside the badge area.
        foreach (var (bitmap, key, name) in new[] { (connected, "Success", "connected"), (waiting, "Warning", "waiting"), (paused, "TrayOff", "paused") })
        {
            AssertNear(Brush(theme, key), bitmap.GetPixel(21, 21), $"{name} badge");
            Assert.Equal(0, bitmap.GetPixel(24, 15).A);
        }

        foreach (var (x, y) in OutsideBadge())
        {
            Assert.Equal(ready.GetPixel(x, y), connected.GetPixel(x, y));
            Assert.Equal(ready.GetPixel(x, y), waiting.GetPixel(x, y));
        }

        // Paused: the head grey and faded.
        foreach (var (x, y) in OutsideBadge())
        {
            var pixel = paused.GetPixel(x, y);
            if (pixel.A == 0)
            {
                continue;
            }

            Assert.True(pixel.A <= 0.45 * 255 + 2, $"paused pixel ({x}, {y}) has alpha {pixel.A}");
            Assert.True(Math.Abs(pixel.R - pixel.G) <= 2 && Math.Abs(pixel.G - pixel.B) <= 2, $"paused pixel ({x}, {y}) is {pixel}, not grey");
        }

        Assert.True(OutsideBadge().Any(point => paused.GetPixel(point.X, point.Y).A > 0), "the paused icon lost the head");
    });

    [Fact]
    public void T_LOGO_04_the_bridge_tray_shows_the_head_without_a_badge() => OnSta(() =>
    {
        using var expected = DrawHost(TrayState.Ready, Theme(dark: false));
        var draw = typeof(Rmb.Bridge.Tray.Views.BridgeWindow).Assembly.GetType("Rmb.Bridge.Tray.BridgeTrayIcon", throwOnError: true)!
            .GetMethod("Draw", BindingFlags.Static | BindingFlags.NonPublic, [])!;
        using var icon = (Icon)draw.Invoke(null, [])!;
        using var actual = icon.ToBitmap();

        Assert.Equal((32, 32), (actual.Width, actual.Height));
        for (var y = 0; y < 32; y++)
        {
            for (var x = 0; x < 32; x++)
            {
                Assert.Equal(expected.GetPixel(x, y), actual.GetPixel(x, y));
            }
        }
    });

    [Fact]
    public void T_LOGO_05_the_installers_get_the_logo()
    {
        var repository = Repository();
        var script = File.ReadAllText(Path.Combine(repository, "build", "package.ps1"));

        Assert.Contains("'--icon', (Join-Path $repository 'src/Rmb.Ui.Theme/Logo/logo.ico')", script, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(repository, "src", "Rmb.Ui.Theme", "Logo", "logo.ico")));
        foreach (var project in new[] { "src/Rmb.Host.App/Rmb.Host.App.csproj", "src/Rmb.Bridge.Tray/Rmb.Bridge.Tray.csproj" })
        {
            Assert.Contains(@"<ApplicationIcon>..\Rmb.Ui.Theme\Logo\logo.ico</ApplicationIcon>",
                File.ReadAllText(Path.Combine(repository, project)), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void T_LOGO_06_both_sidebars_show_the_head_instead_of_the_old_glyph() => OnSta(() =>
    {
        // FS §3.10 (rev 1.2): the head, 24 DIPs, in the sidebar header of each main window. Contract M3l-C4 §7a.
        var engine = new Engine();
        AssertSidebarLogo(new MainWindow(new HomeViewModel(engine), new ActivityViewModel(engine)), "Remote help");

        var profile = Directory.CreateTempSubdirectory("rmb-logo-").FullName;
        try
        {
            var connector = new AppConnector(UserFolders.UnderProfile(profile), @"C:\RMB\rmb-mcp.exe", @"C:\RMB\data", null, TimeProvider.System);
            AssertSidebarLogo(new BridgeWindow(
                new PcsViewModel([new PcRow("perpc", "Per's PC", "Online")]),
                new AddPcViewModel((_, _, _, _) => Task.FromResult(new PairOutcome(true, null))),
                new AppsViewModel(connector),
                new AdvancedViewModel()), "Bridge");
        }
        finally
        {
            Directory.Delete(profile, recursive: true);
        }
    });

    private static void AssertSidebarLogo(Window window, string name)
    {
        try
        {
            var logo = Assert.IsType<System.Windows.Controls.Image>(window.FindName("AppLogo"));
            Assert.Equal((24d, 24d), (logo.Width, logo.Height));
            var source = Assert.IsAssignableFrom<BitmapSource>(logo.Source);
            Assert.Equal(Logo.HeadPixels, source.PixelWidth);
            Assert.Equal(Logo.HeadUri.ToString(), source.ToString());
            Assert.Equal(System.Windows.Media.BitmapScalingMode.HighQuality, System.Windows.Media.RenderOptions.GetBitmapScalingMode(logo));

            // The header holds the head and the app's name, and no longer the old glyph.
            var header = Assert.IsType<System.Windows.Controls.StackPanel>(logo.Parent);
            Assert.Empty(header.Children.OfType<System.Windows.Shapes.Path>());
            Assert.Same(logo, header.Children[0]);
            Assert.Equal(name, Assert.IsType<System.Windows.Controls.TextBlock>(header.Children[1]).Text);
        }
        finally
        {
            window.Close();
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

        public IReadOnlyList<ActivityEntry> ReadActivity() => [];
    }

    private static IEnumerable<(int X, int Y)> OutsideBadge()
    {
        for (var y = 0; y < 32; y++)
        {
            for (var x = 0; x < 32; x++)
            {
                var dx = x + 0.5 - 24;
                var dy = y + 0.5 - 24;
                if (dx * dx + dy * dy > 10.5 * 10.5)
                {
                    yield return (x, y);
                }
            }
        }
    }

    private static int Opaque(Bitmap bitmap)
    {
        var count = 0;
        for (var y = 0; y < bitmap.Height; y++)
        {
            for (var x = 0; x < bitmap.Width; x++)
            {
                if (bitmap.GetPixel(x, y).A > 200)
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static void AssertNear(MediaColor expected, Color actual, string what)
    {
        Assert.True(actual.A == 255
            && Math.Abs(actual.R - expected.R) <= 8 && Math.Abs(actual.G - expected.G) <= 8 && Math.Abs(actual.B - expected.B) <= 8,
            $"{what}: expected about {expected}, found {actual}");
    }

    private static MediaColor Brush(ResourceDictionary theme, string key) => ((SolidColorBrush)theme[key]).Color;

    private static ResourceDictionary Theme(bool dark)
    {
        var theme = new ResourceDictionary();
        ThemeManager.Apply(theme, dark);
        return theme;
    }

    private static Bitmap DrawHost(TrayState state, ResourceDictionary theme)
    {
        var draw = typeof(BannerWindow).Assembly.GetType("Rmb.Host.App.TrayIcon", throwOnError: true)!
            .GetMethod("Draw", BindingFlags.Static | BindingFlags.NonPublic, [typeof(TrayState), typeof(ResourceDictionary)])!;
        using var icon = (Icon)draw.Invoke(null, [state, theme])!;
        return icon.ToBitmap();
    }

    private static string Repository()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "RemoteMcpBridge.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("The repository folder wasn't found above the test folder.");
    }

    private sealed record IconImage(int Size, int BitCount, byte[] Data);

    /// <summary>The images of the exe's first icon group, in the group's order.</summary>
    private static List<IconImage> ReadIcon(string path)
    {
        Assert.True(File.Exists(path), $"{path} is missing");
        var module = LoadLibraryEx(path, 0, LoadLibraryAsDatafile | LoadLibraryAsImageResource);
        if (module == 0)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        try
        {
            nint group = 0;
            EnumResourceNames(module, RtGroupIcon, (_, _, name, _) =>
            {
                group = name;
                return false;
            }, 0);
            Assert.True(group != 0, $"{Path.GetFileName(path)} has no icon");
            var directory = Read(module, group, RtGroupIcon);
            var count = BitConverter.ToUInt16(directory, 4);
            var images = new List<IconImage>();
            for (var i = 0; i < count; i++)
            {
                var entry = 6 + i * 14;
                var width = directory[entry] == 0 ? 256 : directory[entry];
                var bitCount = BitConverter.ToUInt16(directory, entry + 6);
                var id = BitConverter.ToUInt16(directory, entry + 12);
                images.Add(new IconImage(width, bitCount, Read(module, id, RtIcon)));
            }

            return images;
        }
        finally
        {
            FreeLibrary(module);
        }
    }

    private static byte[] Read(nint module, nint name, nint type)
    {
        var resource = FindResource(module, name, type);
        Assert.True(resource != 0, "an icon resource is missing");
        var size = SizeofResource(module, resource);
        var data = LockResource(LoadResource(module, resource));
        var bytes = new byte[size];
        Marshal.Copy(data, bytes, 0, (int)size);
        return bytes;
    }

    private const uint LoadLibraryAsDatafile = 0x00000002;
    private const uint LoadLibraryAsImageResource = 0x00000020;
    private const nint RtIcon = 3;
    private const nint RtGroupIcon = 14;

    private delegate bool EnumResourceNamesCallback(nint module, nint type, nint name, nint parameter);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint LoadLibraryEx(string path, nint file, uint flags);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FreeLibrary(nint module);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumResourceNames(nint module, nint type, EnumResourceNamesCallback callback, nint parameter);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindResource(nint module, nint name, nint type);

    [DllImport("kernel32.dll")]
    private static extern nint LoadResource(nint module, nint resource);

    [DllImport("kernel32.dll")]
    private static extern nint LockResource(nint data);

    [DllImport("kernel32.dll")]
    private static extern uint SizeofResource(nint module, nint resource);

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
}
