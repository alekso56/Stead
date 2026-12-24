using Rmb.Images;

namespace Rmb.Host.Files;

/// <summary>Which image tools the Files server offers (M3n-C1 §5.1).</summary>
/// <param name="Preparer">Makes a large image small enough to show; null when this Host can't.</param>
/// <param name="Copies">The connected Bridge can copy images to and from its user's PC.</param>
public sealed record ImageTools(IImagePreparer? Preparer, bool Copies)
{
    /// <summary>The largest image shown to the AI (M3n-C1 §5.3).</summary>
    public const int MaxShownBytes = 700 * 1024;
}

/// <summary>Makes an image small enough for the AI to look at (M3n-C1 §5.3).</summary>
public interface IImagePreparer
{
    /// <summary>Null when the image can't be opened or is too large to open.</summary>
    PreparedImage? Prepare(ReadOnlyMemory<byte> image, ImageKind kind, CancellationToken cancellationToken);
}

public sealed record PreparedImage(ReadOnlyMemory<byte> Bytes, ImageKind Kind, bool Changed);
