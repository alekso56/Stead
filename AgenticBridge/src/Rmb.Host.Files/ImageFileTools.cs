using System.Buffers.Text;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Rmb.Images;
using static Rmb.Host.Files.WindowsFileSystem;

namespace Rmb.Host.Files;

/// <summary>The Files server's tools for viewing and copying images (M3n-C1 §5).</summary>
internal sealed class ImageFileTools(SharedPathAccess paths, ImageTools images)
{
    private const string NotAnImage = "The file is not a PNG, JPEG, GIF, WebP or BMP image.";
    private const string ReadError = "Windows could not read the file or folder.";

    internal void AddTo(McpServerPrimitiveCollection<McpServerTool> tools, bool allowWrite)
    {
        tools.Add(FilesServer.CreateTool(View, "view_image", ImageToolTexts.ViewImage));
        if (!images.Copies)
        {
            return;
        }

        tools.Add(FilesServer.CreateTool(Get, "get_image", ImageToolTexts.GetImage));
        if (allowWrite)
        {
            tools.Add(FilesServer.CreateTool(Send, "send_image", ImageToolTexts.SendImage, readOnly: false));
        }
    }

    private ValueTask<CallToolResult> View(string path, CancellationToken cancellationToken) => FilesServer.RunAsync(async () =>
    {
        var image = await ReadAsync(path, cancellationToken);
        var shown = images.Preparer?.Prepare(image.Bytes, image.Kind, cancellationToken) ?? AsItIs(image.Bytes, image.Kind);
        var text = $"{image.Name} · {ImageFile.Name(image.Kind)} · {ImageFile.FormatSize(image.Bytes.Length)}"
            + (shown.Changed ? " · shown smaller" : string.Empty);
        return new CallToolResult
        {
            Content = [ImageContentBlock.FromBytes(shown.Bytes, ImageFile.MimeType(shown.Kind)), new TextContentBlock { Text = text }],
        };
    }, ReadError);

    private ValueTask<CallToolResult> Get(string path, CancellationToken cancellationToken) => FilesServer.RunAsync(async () =>
    {
        var image = await ReadAsync(path, cancellationToken);
        return new CallToolResult { Content = [ImageContentBlock.FromBytes(image.Bytes, ImageFile.MimeType(image.Kind))] };
    }, ReadError);

    private ValueTask<CallToolResult> Send(string path, string data, bool replace = false, CancellationToken cancellationToken = default) =>
        FilesServer.RunAsync(() =>
        {
            // Everything about the image is checked before the target file is touched.
            var (bytes, kind) = Decode(data);
            var target = paths.ResolveForMutation(path);
            if (!ImageFile.HasMatchingExtension(path, kind) || !ImageFile.HasMatchingExtension(target.Name, kind))
            {
                throw new SharedPathAccess.PathRefusedException($"The file name must end in {ImageFile.Extension(kind)}.");
            }

            using var parent = target.OpenParent();
            cancellationToken.ThrowIfCancellationRequested();
            using var file = replace ? parent.OpenFileForWrite(target.Name) : parent.CreateNewFile(target.Name);
            // Setting the length first makes a full disk fail before an existing file's content is overwritten.
            RandomAccess.SetLength(file, bytes.Length);
            RandomAccess.Write(file, bytes, fileOffset: 0);
            return ValueTask.FromResult(FilesServer.TextResult($"Saved {target.FullPath} ({ImageFile.Describe(kind, bytes.Length)})"));
        }, ioErrorMessage: "Windows could not write the file.");

    private PreparedImage AsItIs(byte[] bytes, ImageKind kind)
    {
        if (bytes.Length > ImageTools.MaxShownBytes || kind == ImageKind.Bmp)
        {
            throw new SharedPathAccess.PathRefusedException(images.Copies
                ? "This image is too large to show. Copy it with get_image instead."
                : "This image is too large to show.");
        }

        return new PreparedImage(bytes, kind, Changed: false);
    }

    private async ValueTask<(string Name, ImageKind Kind, byte[] Bytes)> ReadAsync(string path, CancellationToken cancellationToken)
    {
        using var file = paths.Open(path, Access.ReadFile, out var finalPath);
        if (File.GetAttributes(file).HasFlag(FileAttributes.Directory))
        {
            throw new SharedPathAccess.PathRefusedException("The path must name a file.");
        }

        using var stream = new FileStream(file, FileAccess.Read);
        var length = stream.Length;
        if (length > ImageFile.MaxBytes)
        {
            throw new SharedPathAccess.PathRefusedException("Images over 25 MB cannot be read.");
        }

        var bytes = new byte[(int)length];
        await stream.ReadExactlyAsync(bytes, cancellationToken);
        // The file is opened without write sharing, so its length can't change under this read.
        var kind = ImageFile.Detect(bytes) ?? throw new SharedPathAccess.PathRefusedException(NotAnImage);
        return (Path.GetFileName(finalPath), kind, bytes);
    }

    private static (byte[] Bytes, ImageKind Kind) Decode(string data)
    {
        if (data is null || !Base64.IsValid(data, out var length))
        {
            throw new SharedPathAccess.PathRefusedException("The image data must be base64.");
        }

        if (length > ImageFile.MaxBytes)
        {
            throw new SharedPathAccess.PathRefusedException("Images over 25 MB cannot be written.");
        }

        var bytes = Convert.FromBase64String(data);
        var kind = ImageFile.Detect(bytes) ?? throw new SharedPathAccess.PathRefusedException(NotAnImage);
        return (bytes, kind);
    }
}
