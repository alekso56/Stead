using Microsoft.Win32.SafeHandles;
using static Rmb.Host.Files.WindowsFileSystem;

namespace Rmb.Host.Files;

internal sealed class SharedPathAccess
{
    private const int MaxLinkHops = 63;
    private readonly string[] _finalRoots;
    private readonly string[] _rootPaths;

    internal SharedPathAccess(SharedFolders folders)
    {
        var configuredRoots = folders.Roots.Select(NormalizeAbsolutePath).ToArray();
        _finalRoots = configuredRoots.Select(ResolveRoot).ToArray();
        _rootPaths = configuredRoots.Concat(_finalRoots).OrderByDescending(path => path.Length).ToArray();
    }

    internal SafeFileHandle Open(string path, Access access, out string finalPath)
    {
        var resolvedPath = Resolve(NormalizeAbsolutePath(path)).ExistingPath;
        var handle = OpenWithinRoots(resolvedPath, access, out finalPath);
        try
        {
            if (File.GetAttributes(handle).HasFlag(FileAttributes.ReparsePoint))
            {
                throw new PathRefusedException("The file or folder changed while it was being opened. Try again.");
            }

            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    internal MutationPath ResolveForMutation(string path, bool allowMissing = true, bool requireNew = false) =>
        Resolve(NormalizeAbsolutePath(path), allowMissing, requireNew);

    internal static string NormalizeAbsolutePath(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        path = RemoveExtendedPrefix(path.Replace('/', '\\'));
        var drivePath = HasDrivePrefix(path);
        if (!Path.IsPathFullyQualified(path) || (!drivePath && !path.StartsWith(@"\\", StringComparison.Ordinal)) ||
            path.AsSpan(drivePath ? 2 : 0).Contains(':') || path.AsSpan().IndexOfAny('?', '*', '\0') >= 0 ||
            path.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            throw new ArgumentException("An absolute Windows file or folder path is required.", nameof(path));
        }

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    internal static string RemoveExtendedPrefix(string path)
    {
        const string extendedUnc = @"\\?\UNC\";
        const string extended = @"\\?\";
        if (path.StartsWith(extendedUnc, StringComparison.OrdinalIgnoreCase))
        {
            return @"\\" + path[extendedUnc.Length..];
        }

        return path.StartsWith(extended, StringComparison.Ordinal) && HasDrivePrefix(path[extended.Length..])
            ? path[extended.Length..]
            : path;
    }

    private static bool HasDrivePrefix(string path) => path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\';

    private static string ResolveRoot(string root)
    {
        using var handle = WindowsFileSystem.Open(root, Access.Metadata, followLinks: true);
        if (!File.GetAttributes(handle).HasFlag(FileAttributes.Directory))
        {
            throw new ArgumentException("Each shared root must be a folder.");
        }

        return GetFinalPath(handle);
    }

    private MutationPath Resolve(string path, bool allowMissing = false, bool requireNew = false)
    {
        for (var linkHops = 0; linkHops <= MaxLinkHops; linkHops++)
        {
            var root = _rootPaths.FirstOrDefault(root => IsWithin(path, root, StringComparison.OrdinalIgnoreCase));
            if (root is null)
            {
                throw OutsideSharedFolders();
            }

            // Resolve the owner-configured root, then inspect each descendant before following it.
            using var rootHandle = OpenWithinRoots(path[..root.Length], Access.Metadata, out var currentPath, followLinks: true);
            var segments = path[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            var followedLink = false;
            foreach (var (index, segment) in segments.Index())
            {
                var entryPath = Path.Combine(currentPath, segment);
                using var entry = OpenEntry(entryPath, out var entryFinalPath);
                if (entry is null)
                {
                    return new MutationPath(currentPath, segments[index..]);
                }

                currentPath = entryFinalPath;
                if (requireNew && index == segments.Length - 1)
                {
                    throw new PathRefusedException("The destination already exists.");
                }

                if (!File.GetAttributes(entry).HasFlag(FileAttributes.ReparsePoint))
                {
                    continue;
                }

                var target = new FileInfo(ToExtendedPath(currentPath)).LinkTarget;
                if (target is null)
                {
                    throw new PathRefusedException("This kind of file system link cannot be resolved safely.");
                }

                path = ResolveLinkPath(entryPath, target, segments.AsSpan(index + 1));
                followedLink = true;
                break;
            }

            if (!followedLink)
            {
                if (requireNew)
                {
                    throw new PathRefusedException("The destination already exists.");
                }

                return new MutationPath(currentPath, []);
            }
        }

        throw new PathRefusedException("The path contains too many links or a link loop.");

        SafeFileHandle? OpenEntry(string entryPath, out string entryFinalPath)
        {
            try
            {
                return OpenWithinRoots(entryPath, Access.Metadata, out entryFinalPath);
            }
            catch (FileNotFoundException) when (allowMissing)
            {
                entryFinalPath = string.Empty;
                return null;
            }
        }
    }

    private static string ResolveLinkPath(string entryPath, string target, Span<string> remainingSegments)
    {
        try
        {
            if (!Path.IsPathRooted(target))
            {
                target = Path.Combine(Path.GetDirectoryName(entryPath)!, target);
            }

            var targetPath = NormalizeAbsolutePath(target);
            return remainingSegments.IsEmpty ? targetPath : Path.Combine(targetPath, Path.Combine(remainingSegments));
        }
        catch (ArgumentException)
        {
            throw new PathRefusedException("This kind of file system link cannot be resolved safely.");
        }
    }

    private SafeFileHandle OpenWithinRoots(string path, Access access, out string finalPath, bool followLinks = false)
    {
        var handle = WindowsFileSystem.Open(path, access, followLinks);
        try
        {
            var resolvedPath = GetFinalPath(handle);
            // Compare the names returned by Windows exactly. NTFS directories can be case-sensitive.
            if (!_finalRoots.Any(root => IsWithin(resolvedPath, root, StringComparison.Ordinal)))
            {
                throw OutsideSharedFolders();
            }

            finalPath = resolvedPath;
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static bool IsWithin(string path, string root, StringComparison comparison) =>
        path.StartsWith(root, comparison) &&
        (path.Length == root.Length || root.EndsWith('\\') || path[root.Length] == '\\');

    private static PathRefusedException OutsideSharedFolders() => new("The path is outside the shared folders.");

    internal readonly record struct MutationPath(string ExistingPath, string[] MissingNames)
    {
        internal string FullPath => MissingNames.Length == 0 ? ExistingPath : Path.Combine(ExistingPath, Path.Combine(MissingNames));

        internal string Name => MissingNames.Length == 0 ? Path.GetFileName(ExistingPath) : MissingNames[^1];

        internal MutationDirectory OpenParent()
        {
            if (MissingNames.Length > 1)
            {
                throw new PathRefusedException("The destination's parent folder does not exist.");
            }

            var parent = MissingNames.Length == 0 ? Path.GetDirectoryName(ExistingPath) : ExistingPath;
            if (parent is null)
            {
                throw new PathRefusedException("The path must name a file or folder below a volume or network share root.");
            }

            return MutationDirectory.Open(parent);
        }
    }

    internal sealed class PathRefusedException(string message) : IOException(message);
}
