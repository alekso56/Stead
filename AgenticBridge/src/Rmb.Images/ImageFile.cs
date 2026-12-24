using System.Globalization;

namespace Rmb.Images;

/// <summary>The image types that can be viewed and copied between the PCs (M3n-C1 §4, I1).</summary>
public enum ImageKind
{
    Png,
    Jpeg,
    Gif,
    WebP,
    Bmp,
}

/// <summary>Recognizes images by their content and describes them (M3n-C1 §4).</summary>
public static class ImageFile
{
    /// <summary>The largest image that can be copied (I3).</summary>
    public const int MaxBytes = 25 * 1024 * 1024;

    private const int BmpFileHeaderSize = 14;

    public static ImageKind? Detect(ReadOnlySpan<byte> start) => start switch
    {
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, ..] => ImageKind.Png,
        [0xFF, 0xD8, 0xFF, ..] => ImageKind.Jpeg,
        [(byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'7' or (byte)'9', (byte)'a', ..] => ImageKind.Gif,
        [(byte)'R', (byte)'I', (byte)'F', (byte)'F', _, _, _, _, (byte)'W', (byte)'E', (byte)'B', (byte)'P', ..] => ImageKind.WebP,
        // Two letters alone would also match ordinary text, so check the header's reserved zeros and header size too.
        [(byte)'B', (byte)'M', _, _, _, _, 0, 0, 0, 0, _, _, _, _, >= 12 and <= 124, 0, 0, 0, ..] when start.Length > BmpFileHeaderSize => ImageKind.Bmp,
        _ => null,
    };

    public static string MimeType(ImageKind kind) => kind switch
    {
        ImageKind.Png => "image/png",
        ImageKind.Jpeg => "image/jpeg",
        ImageKind.Gif => "image/gif",
        ImageKind.WebP => "image/webp",
        ImageKind.Bmp => "image/bmp",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public static string Name(ImageKind kind) => kind switch
    {
        ImageKind.Png => "PNG",
        ImageKind.Jpeg => "JPEG",
        ImageKind.Gif => "GIF",
        ImageKind.WebP => "WebP",
        ImageKind.Bmp => "BMP",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public static string Extension(ImageKind kind) => kind switch
    {
        ImageKind.Png => ".png",
        ImageKind.Jpeg => ".jpg",
        ImageKind.Gif => ".gif",
        ImageKind.WebP => ".webp",
        ImageKind.Bmp => ".bmp",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public static bool HasMatchingExtension(string fileName, ImageKind kind)
    {
        var extension = Path.GetExtension(fileName);
        return extension.Equals(Extension(kind), StringComparison.OrdinalIgnoreCase)
            || (kind == ImageKind.Jpeg && extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase));
    }

    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes} bytes"),
        < 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0} KB"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024.0):0.#} MB"),
    };

    /// <summary>"PNG, 1.2 MB".</summary>
    public static string Describe(ImageKind kind, long bytes) => $"{Name(kind)}, {FormatSize(bytes)}";
}
