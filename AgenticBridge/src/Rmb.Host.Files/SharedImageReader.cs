using Rmb.Images;
using static Rmb.Host.Files.WindowsFileSystem;

namespace Rmb.Host.Files;

/// <summary>An image read from a shared folder; the name is the file's real one.</summary>
public sealed record SharedImage(string Name, ImageKind Kind, byte[] Bytes);

/// <summary>A picture that isn't shown; the message is written for the owner (M3o-C3 §2.1).</summary>
public sealed class SharedImageException(string message) : Exception(message);

/// <summary>Reads pictures for the Chat page, only from the shared folders (M3o-C3 §2.1, S22).</summary>
public sealed class SharedImageReader(SharedFolders folders)
{
    public const string NotAPicture = "This file isn't a picture RemoteHelp can show";

    private const string NotFound = "Picture not found";
    private const string NotShared = "This picture isn't in a shared folder";

    public async Task<SharedImage> ReadAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            // A shared folder that is gone, such as an unplugged drive, must not hide the others.
            var paths = new SharedPathAccess(new SharedFolders(folders.Roots.Where(Directory.Exists)));
            // The path's text is checked against the shared folders before anything is opened, so no server it names is contacted.
            using var file = paths.Open(path, Access.ReadFile, out var finalPath);
            if (File.GetAttributes(file).HasFlag(FileAttributes.Directory))
            {
                throw new SharedImageException(NotFound);
            }

            await using var stream = new FileStream(file, FileAccess.Read);
            if (stream.Length > ImageFile.MaxBytes)
            {
                throw new SharedImageException("This picture is larger than 25 MB");
            }

            var bytes = new byte[stream.Length];
            await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
            return new SharedImage(Path.GetFileName(finalPath), ImageFile.Detect(bytes) ?? throw new SharedImageException(NotAPicture), bytes);
        }
        catch (Exception exception) when (exception is SharedPathAccess.PathRefusedException or ArgumentException)
        {
            throw new SharedImageException(NotShared);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new SharedImageException(NotFound);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new SharedImageException("Windows could not open this picture");
        }
    }
}
