using System.Text;
using Rmb.Images;
using Rmb.TestSupport;

namespace Rmb.Host.Tests;

/// <summary>I1, I3: which files count as images. Contract M3n-C1 §4.</summary>
public sealed class ImageFileTests
{
    [Fact]
    public void T_IMG_01_the_kind_comes_from_the_content()
    {
        Assert.Equal(ImageKind.Png, ImageFile.Detect(TestImages.Png));
        Assert.Equal(ImageKind.Jpeg, ImageFile.Detect(TestImages.Jpeg));
        Assert.Equal(ImageKind.Gif, ImageFile.Detect(TestImages.Gif));
        Assert.Equal(ImageKind.WebP, ImageFile.Detect(TestImages.WebP));
        Assert.Equal(ImageKind.Bmp, ImageFile.Detect(TestImages.Bmp));
    }

    [Theory]
    [InlineData("")]
    [InlineData("BM")]
    [InlineData("BMW is a car maker, this is a text file")]
    [InlineData("GIF80a not really")]
    [InlineData("RIFF....WAVEfmt ")]
    [InlineData("MZ this program cannot be run in DOS mode")]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg'></svg>")]
    public void T_IMG_02_other_content_is_not_an_image(string content) =>
        Assert.Null(ImageFile.Detect(Encoding.ASCII.GetBytes(content)));

    [Fact]
    public void T_IMG_03_names_types_and_sizes()
    {
        Assert.Equal(26_214_400, ImageFile.MaxBytes);
        Assert.Equal(["image/png", "image/jpeg", "image/gif", "image/webp", "image/bmp"], Enum.GetValues<ImageKind>().Select(ImageFile.MimeType));
        Assert.True(ImageFile.HasMatchingExtension("a.PNG", ImageKind.Png));
        Assert.True(ImageFile.HasMatchingExtension(@"C:\x\a.jpeg", ImageKind.Jpeg));
        Assert.True(ImageFile.HasMatchingExtension("a.jpg", ImageKind.Jpeg));
        Assert.False(ImageFile.HasMatchingExtension("a.png", ImageKind.Jpeg));
        Assert.False(ImageFile.HasMatchingExtension("png", ImageKind.Png));
        Assert.Equal("812 bytes", ImageFile.FormatSize(812));
        Assert.Equal("12 KB", ImageFile.FormatSize(12 * 1024));
        Assert.Equal("PNG, 1.5 MB", ImageFile.Describe(ImageKind.Png, 1536 * 1024));
        Assert.Equal("25 MB", ImageFile.FormatSize(ImageFile.MaxBytes));
    }
}
