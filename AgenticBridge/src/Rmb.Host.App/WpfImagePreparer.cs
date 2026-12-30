using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rmb.Host.Files;
using Rmb.Images;

namespace Rmb.Host.App;

/// <summary>Shrinks images for the AI to look at with Windows' own image code (M3n-C1 §5.3).</summary>
public sealed class WpfImagePreparer : IImagePreparer
{
    public const int MaxSide = 1568;
    public const int MaxShownBytes = ImageTools.MaxShownBytes;
    public const long MaxPixels = 100_000_000;

    private static readonly int[] JpegQualities = [90, 75, 60, 45];

    public PreparedImage? Prepare(ReadOnlyMemory<byte> image, ImageKind kind, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return PrepareOpened(image, kind, cancellationToken);
        }
        catch (Exception exception) when (IsUnreadableImage(exception))
        {
            return null;
        }
    }

    /// <summary>What Windows' decoders throw for a damaged image or one they have no codec for.</summary>
    internal static bool IsUnreadableImage(Exception exception) => exception is NotSupportedException or FormatException or ArgumentException
        or InvalidOperationException or ArithmeticException or IOException or ExternalException;

    private static PreparedImage? PrepareOpened(ReadOnlyMemory<byte> image, ImageKind kind, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream(image.ToArray(), writable: false);
        // Only the header is read here; the pixels are decoded when first used. An animation gives its first frame.
        // A damaged color profile must not keep the AI from seeing the image.
        var source = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile,
            BitmapCacheOption.None).Frames[0];
        var width = source.PixelWidth;
        var height = source.PixelHeight;
        if ((long)width * height > MaxPixels)
        {
            return null;
        }

        var longest = Math.Max(width, height);
        if (longest <= MaxSide && image.Length <= MaxShownBytes && kind != ImageKind.Bmp)
        {
            return new PreparedImage(image, kind, Changed: false);
        }

        var side = Math.Min(longest, MaxSide);
        var scaled = Scale(source, side);
        if (kind != ImageKind.Jpeg)
        {
            var png = Encode(new PngBitmapEncoder(), scaled);
            if (png.Length <= MaxShownBytes)
            {
                return new PreparedImage(png, ImageKind.Png, Changed: true);
            }
        }

        // Lower the quality first, then the size. A small enough picture always fits, so this ends.
        while (true)
        {
            var opaque = OnWhite(scaled);
            foreach (var quality in JpegQualities)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var jpeg = Encode(new JpegBitmapEncoder { QualityLevel = quality }, opaque);
                if (jpeg.Length <= MaxShownBytes)
                {
                    return new PreparedImage(jpeg, ImageKind.Jpeg, Changed: true);
                }
            }

            side = side * 3 / 4;
            scaled = Scale(source, side);
        }
    }

    /// <summary>The image with its longest side at most <paramref name="side"/> pixels, decoded once.</summary>
    private static BitmapSource Scale(BitmapSource source, int side)
    {
        var factor = Math.Min(1.0, (double)side / Math.Max(source.PixelWidth, source.PixelHeight));
        var scaled = factor < 1
            ? new TransformedBitmap(source, new ScaleTransform(Factor(source.PixelWidth), Factor(source.PixelHeight)))
            : source;
        var decoded = new CachedBitmap(scaled, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        decoded.Freeze();
        return decoded;

        // A very long, thin image keeps at least one pixel across.
        double Factor(int length) => Math.Max(1.0, Math.Round(length * factor)) / length;
    }

    /// <summary>JPEG has no transparency, so what shows through is made white.</summary>
    private static BitmapSource OnWhite(BitmapSource source)
    {
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var stride = converted.PixelWidth * 4;
        var pixels = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(pixels, stride, 0);
        for (var pixel = 0; pixel < pixels.Length; pixel += 4)
        {
            var alpha = pixels[pixel + 3];
            for (var channel = pixel; channel < pixel + 3; channel++)
            {
                pixels[channel] = (byte)((pixels[channel] * alpha + 255 * (255 - alpha)) / 255);
            }
        }

        var opaque = BitmapSource.Create(converted.PixelWidth, converted.PixelHeight, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
        opaque.Freeze();
        return opaque;
    }

    private static byte[] Encode(BitmapEncoder encoder, BitmapSource source)
    {
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
