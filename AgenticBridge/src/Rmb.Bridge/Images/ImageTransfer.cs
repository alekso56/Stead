using Rmb.Images;

namespace Rmb.Bridge.Images;

/// <summary>A refused copy; the message is written for the AI (M3n-C1 §6.1).</summary>
public sealed class ImageTransferException(string message) : Exception(message);

/// <summary>An image read from the transfer folder.</summary>
public sealed record LocalImage(string Name, ImageKind Kind, byte[] Bytes);

/// <summary>Reads and writes images in the one transfer folder on the AI PC, and nowhere else (M3n-C1 §6.1, S21).</summary>
public sealed class ImageTransfer(string folder)
{
    private const int MaxNameLength = 255;
    private const int BufferSize = 81920;

    private static readonly HashSet<string> DeviceNames = new(
        new[] { "CON", "PRN", "AUX", "NUL", "CLOCK$", "CONIN$", "CONOUT$" }
            .Concat("0123456789¹²³".SelectMany(digit => new[] { $"COM{digit}", $"LPT{digit}" })),
        StringComparer.OrdinalIgnoreCase);

    private volatile string _folder = folder;

    /// <summary>The next copy uses a changed folder.</summary>
    public string Folder
    {
        get => _folder;
        set => _folder = value;
    }

    /// <summary>Saves an image from a PC into that PC's subfolder and returns the full path.</summary>
    public async Task<string> SaveAsync(string alias, string remotePath, ReadOnlyMemory<byte> bytes, string? name, bool replace,
        CancellationToken cancellationToken)
    {
        // The PC chose these bytes, so they are checked before anything is created.
        var kind = Check(bytes.Span, bytes.Length);
        if (!IsPlainName(alias))
        {
            throw new ImageTransferException("The PC's short name can't be used as a folder name. Rename the PC in the Bridge.");
        }

        var fileName = name ?? Path.GetFileName(remotePath);
        if (IsPlainName(fileName) && !ImageFile.HasMatchingExtension(fileName, kind))
        {
            fileName += ImageFile.Extension(kind);
        }

        if (!IsPlainName(fileName))
        {
            throw new ImageTransferException("Use a plain file name such as screen.png.");
        }

        var root = FullFolder();
        var path = Path.Combine(root, alias, fileName);
        var exists = $"{path} already exists. Set replace to true to replace it, or give another name.";
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(root);
            using var rootHandle = RealPath.OpenFolder(root);
            var realRoot = RealPath.Of(rootHandle);
            var subfolder = Path.Combine(realRoot, alias);
            Directory.CreateDirectory(subfolder);
            using var subfolderHandle = RealPath.OpenFolder(subfolder);
            var realSubfolder = RealPath.Of(subfolderHandle);
            if (!IsInside(realSubfolder, realRoot, StringComparison.Ordinal))
            {
                throw new ImageTransferException($"{Path.Combine(root, alias)} leads outside {root}, so nothing was saved there.");
            }

            // Writing to the real location means a link changed from now on can't redirect the copy.
            var destination = Path.Combine(realSubfolder, fileName);
            if (!replace && Path.Exists(destination))
            {
                throw new ImageTransferException(exists);
            }

            var temporary = Path.Combine(realSubfolder, $"{Guid.NewGuid():N}.tmp");
            try
            {
                await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, useAsync: true))
                {
                    await file.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                }

                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporary, destination, replace);
            }
            catch (IOException) when (!replace && Path.Exists(destination))
            {
                // Another copy took the name while this one was being written.
                throw new ImageTransferException(exists);
            }
            finally
            {
                File.Delete(temporary);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ImageTransferException($"Could not save {path}. {exception.Message}");
        }

        return path;
    }

    /// <summary>Reads an image named relative to the folder, or by a full path inside it.</summary>
    public async Task<LocalImage> ReadAsync(string file, CancellationToken cancellationToken)
    {
        var root = FullFolder();
        var outside = $"Put the image in {root} first.";
        var missing = $"The file does not exist. {outside}";
        // Refused on its text first, so a network path or device is never opened.
        var path = PathInside(root, file) ?? throw new ImageTransferException(outside);
        try
        {
            using var rootHandle = RealPath.OpenFolder(root);
            if (Directory.Exists(path))
            {
                throw new ImageTransferException($"{path} is a folder, not an image.");
            }

            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, useAsync: true);
            // The opened file decides: a link inside the folder can lead anywhere.
            if (!IsInside(RealPath.Of(stream.SafeFileHandle), RealPath.Of(rootHandle), StringComparison.Ordinal))
            {
                throw new ImageTransferException(outside);
            }

            CheckSize(stream.Length);
            var bytes = new byte[stream.Length];
            await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
            return new LocalImage(Path.GetFileName(path), Check(bytes, bytes.Length), bytes);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new ImageTransferException(missing);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ImageTransferException($"Could not read {path}. {exception.Message}");
        }
    }

    private string FullFolder()
    {
        var current = Folder;
        return Path.IsPathFullyQualified(current)
            ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(current))
            : throw new ImageTransferException("The transfer folder isn't a full path. Choose it again in the Bridge.");
    }

    /// <summary>The full path <paramref name="file"/> names, when its text is inside the folder.</summary>
    private static string? PathInside(string root, string file)
    {
        if (string.IsNullOrWhiteSpace(file) || file.Contains('\0'))
        {
            return null;
        }

        var path = Path.GetFullPath(file, root);
        // A colon past the folder would name a hidden stream of a file.
        return IsInside(path, root, StringComparison.OrdinalIgnoreCase) && !path.AsSpan(root.Length).Contains(':') ? path : null;
    }

    /// <summary>Whole path segments are compared: images2 is not inside images.</summary>
    private static bool IsInside(string path, string folder, StringComparison comparison)
    {
        var prefix = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
        return path.Length > prefix.Length && path.StartsWith(prefix, comparison);
    }

    private static bool IsPlainName(string name) =>
        !string.IsNullOrWhiteSpace(name)
        && name.Length <= MaxNameLength
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && name[^1] is not ('.' or ' ')
        && !DeviceNames.Contains(name.Split('.')[0].TrimEnd(' '));

    private static void CheckSize(long length)
    {
        if (length > ImageFile.MaxBytes)
        {
            throw new ImageTransferException("Images over 25 MB cannot be copied.");
        }
    }

    private static ImageKind Check(ReadOnlySpan<byte> bytes, long length)
    {
        CheckSize(length);
        return ImageFile.Detect(bytes)
            ?? throw new ImageTransferException("The file is not a PNG, JPEG, GIF, WebP or BMP image.");
    }
}
