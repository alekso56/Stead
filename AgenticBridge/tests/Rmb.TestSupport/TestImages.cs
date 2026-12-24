namespace Rmb.TestSupport;

/// <summary>Images for the tests of M3n: a real tiny PNG, and content that only has the right signature.</summary>
public static class TestImages
{
    /// <summary>A valid 1 × 1 PNG.</summary>
    public static byte[] Png { get; } = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    public static byte[] Jpeg { get; } = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, .. "JFIF"u8, 0x00];

    public static byte[] Gif { get; } = [.. "GIF89a"u8, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00];

    public static byte[] WebP { get; } = [.. "RIFF"u8, 0x10, 0x00, 0x00, 0x00, .. "WEBPVP8 "u8];

    public static byte[] Bmp { get; } = [.. "BM"u8, 0x3A, 0, 0, 0, 0, 0, 0, 0, 0x36, 0, 0, 0, 40, 0, 0, 0, 1, 0, 0, 0];

    /// <summary>The PNG followed by other bytes up to the size, all different enough to notice a changed copy.</summary>
    public static byte[] PngOfSize(int size)
    {
        var bytes = new byte[size];
        new Random(20261224).NextBytes(bytes);
        Png.CopyTo(bytes, 0);
        return bytes;
    }
}
