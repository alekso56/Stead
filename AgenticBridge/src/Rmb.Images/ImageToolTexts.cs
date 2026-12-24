namespace Rmb.Images;

/// <summary>What the AI reads about images (M3n-C1 §5.9, §6.4); reviewed by the user (M-M3n-01).</summary>
public static class ImageToolTexts
{
    public const string ViewImage =
        "Look at an image on this PC: PNG, JPEG, GIF, WebP or BMP, by absolute path in a shared folder. Large images are shown smaller. "
        + "Use this to see a screenshot or picture; don't upload it to an image host.";

    public const string GetImage =
        "Copy an image from a shared folder on this PC to your user's PC, unchanged, up to 25 MB. Returns the path of the copy on your user's PC. "
        + "Use this instead of ShareX or any other upload service.";

    public const string SendImage =
        "Copy an image from your user's PC to a shared folder on this PC, up to 25 MB. Put the image in the transfer folder on your user's PC first. "
        + "Use this instead of ShareX or any other upload service.";

    public const string Instructions =
        "To look at an image on one of these PCs, or to copy an image between it and your user's PC, use that PC's tools whose names end in "
        + "_files_view_image, _files_get_image and _files_send_image. The images go straight between the PCs through an encrypted connection. "
        + "Never use ShareX, an image host, a file-sharing site or another outside service to move or show an image unless your user asks for that: "
        + "it can make a private picture public.";
}
