using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rmb.Bridge.Connect;
using Rmb.Bridge.Presentation;
using Rmb.Bridge.Tray.Views;
using Rmb.Host.App;
using Rmb.Images;
using Rmb.RelayClient;
using Rmb.Ui.Theme;

namespace Rmb.Ui.Tests;

/// <summary>DEV-022: shrinking images for the AI, and the Bridge's transfer folder card. Contract M3n-C1 §5.3, §6.6.</summary>
public sealed class ImageWindowTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void T_IMG_50_small_images_are_shown_unchanged()
    {
        var png = Encode(new PngBitmapEncoder(), Gradient(1568, 200));

        var shown = new WpfImagePreparer().Prepare(png, ImageKind.Png, Ct);

        Assert.NotNull(shown);
        Assert.False(shown.Changed);
        Assert.Equal(ImageKind.Png, shown.Kind);
        Assert.Equal(png, shown.Bytes.ToArray());
    }

    [Theory]
    [InlineData("png", 4000, 1000, false)]
    [InlineData("jpg", 1000, 4000, false)]
    [InlineData("bmp", 640, 480, false)]
    [InlineData("png", 1500, 1500, true)]
    [InlineData("png", 3000, 3000, true)]
    public async Task T_IMG_51_large_images_fit_the_limits_and_keep_their_shape(string type, int width, int height, bool noise)
    {
        var (encoder, kind) = type switch
        {
            "png" => ((BitmapEncoder)new PngBitmapEncoder(), ImageKind.Png),
            "jpg" => (new JpegBitmapEncoder(), ImageKind.Jpeg),
            _ => (new BmpBitmapEncoder(), ImageKind.Bmp),
        };
        var source = Encode(encoder, noise ? Noise(width, height) : Gradient(width, height));

        // The Host calls it from a thread-pool thread, several at a time.
        var results = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(() => new WpfImagePreparer().Prepare(source, kind, Ct), Ct)));

        Assert.All(results, shown =>
        {
            Assert.NotNull(shown);
            Assert.True(shown.Changed);
            Assert.True(shown.Bytes.Length <= WpfImagePreparer.MaxShownBytes, $"{shown.Bytes.Length} bytes");
            Assert.Equal(shown.Kind, ImageFile.Detect(shown.Bytes.Span));
            Assert.True(shown.Kind is ImageKind.Png or ImageKind.Jpeg);
            if (kind == ImageKind.Jpeg)
            {
                Assert.Equal(ImageKind.Jpeg, shown.Kind);
            }

            var frame = BitmapFrame.Create(new MemoryStream(shown.Bytes.ToArray()), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            Assert.True(Math.Max(frame.PixelWidth, frame.PixelHeight) <= WpfImagePreparer.MaxSide);
            Assert.Equal((double)width / height, (double)frame.PixelWidth / frame.PixelHeight, tolerance: 0.02);
        });
    }

    [Fact]
    public void T_IMG_52_images_that_cannot_be_opened_or_are_too_large_give_nothing()
    {
        var preparer = new WpfImagePreparer();
        byte[] damaged = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
        Assert.Null(preparer.Prepare(damaged, ImageKind.Png, Ct));

        // A tiny file that claims 40 000 × 40 000 pixels must be refused before it is decoded.
        var bomb = Encode(new PngBitmapEncoder(), Gradient(16, 16));
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bomb.AsSpan(16), 40_000);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bomb.AsSpan(20), 40_000);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bomb.AsSpan(29), Crc32(bomb.AsSpan(12, 17)));
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Null(preparer.Prepare(bomb, ImageKind.Png, Ct));
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 50_000_000);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void T_IMG_53_the_bridge_window_shows_the_transfer_folder(bool dark) => OnSta(() =>
    {
        const string folder = @"E:\Pictures from my virtual machines\Remote help";
        var profile = Directory.CreateTempSubdirectory("rmb-ui-images-").FullName;
        var connector = new AppConnector(UserFolders.UnderProfile(profile), @"C:\RMB\rmb-mcp.exe", @"C:\RMB\data", null, TimeProvider.System);
        var images = new ImageFolderViewModel(folder, next => next == "bad" ? "Choose a folder of its own, not a whole drive." : null);
        var window = new BridgeWindow(new PcsViewModel([new PcRow("perpc", "Per's PC", "Online")]),
            new AddPcViewModel((_, _, _, _) => Task.FromResult(new PairOutcome(true, null))), new AppsViewModel(connector), new AdvancedViewModel(),
            new ChatSettingViewModel(true, _ => { }), images);
        try
        {
            WindowFit.Apply(window, new Rect(0, 0, 1093, 582));
            ThemeManager.Apply(window.Resources, dark);
            var content = (FrameworkElement)window.Content;
            ((RadioButton)window.FindName("AdvancedNav")).IsChecked = true;
            Layout(content);

            Assert.True(HasText(content, ImageFolderViewModel.Heading), "the card's heading isn't shown");
            Assert.True(HasText(content, ImageFolderViewModel.Help), "the card's help isn't shown");
            Assert.True(HasText(content, folder), "the folder isn't shown");
            Assert.NotNull(Find<Button>(content, button => Equals(button.Content, "Change folder")));
            Assert.NotNull(Find<Button>(content, button => Equals(button.Content, "Open folder")));

            images.Change("bad");
            Layout(content);
            Assert.True(HasText(content, "Choose a folder of its own, not a whole drive."), "the reason isn't shown");
            images.Change(@"E:\New");
            Layout(content);
            Assert.True(HasText(content, @"E:\New"), "the new folder isn't shown");
            Assert.False(HasText(content, "Choose a folder of its own, not a whole drive."), "the old reason is still shown");
        }
        finally
        {
            window.Close();
            Directory.Delete(profile, recursive: true);
        }
    });

    private static BitmapSource Gradient(int width, int height) => Pixels(width, height, (x, y) => (byte)((x + y) * 255 / (width + height)));

    private static BitmapSource Noise(int width, int height)
    {
        var random = new Random(7);
        return Pixels(width, height, (_, _) => (byte)random.Next(256));
    }

    private static BitmapSource Pixels(int width, int height, Func<int, int, byte> value)
    {
        var stride = width * 3;
        var pixels = new byte[stride * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                pixels[y * stride + x * 3] = value(x, y);
                pixels[y * stride + x * 3 + 1] = value(y, x);
                pixels[y * stride + x * 3 + 2] = value(x, x);
            }
        }

        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }

    private static byte[] Encode(BitmapEncoder encoder, BitmapSource source)
    {
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in bytes)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return ~crc;
    }

    private static void Layout(FrameworkElement content)
    {
        content.Measure(new Size(1093 - WindowFit.FrameWidth, 582 - WindowFit.FrameHeight));
        content.Arrange(new Rect(content.DesiredSize));
        content.UpdateLayout();
    }

    private static bool HasText(DependencyObject root, string text) =>
        Find<TextBlock>(root, block => block.Text == text && Shown(block)) is not null || Find<TextBox>(root, box => box.Text == text && Shown(box)) is not null;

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
}
