using System.IO.Enumeration;
using System.Text;
using Microsoft.Win32.SafeHandles;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using static Rmb.Host.Files.WindowsFileSystem;

namespace Rmb.Host.Files;

/// <summary>Creates the built-in Files MCP server.</summary>
public static class FilesServer
{
    /// <summary>Offers write tools when <paramref name="allowWrite"/> is true.</summary>
    public static McpServerOptions CreateServerOptions(SharedFolders folders, bool allowWrite = false, ImageTools? images = null)
    {
        ArgumentNullException.ThrowIfNull(folders);
        var paths = new SharedPathAccess(folders);
        var tools = new FileTools(folders, paths);
        McpServerPrimitiveCollection<McpServerTool> toolCollection =
        [
            CreateTool(tools.ListFolder, "list_folder", "List a folder by absolute path. Use an empty path to list shared roots."),
            CreateTool(tools.ReadFile, "read_file", "Read a UTF-8 file by absolute path, up to 10 MB."),
            CreateTool(tools.SearchFiles, "search_files", "Search an absolute folder path recursively using a file-name wildcard."),
            CreateTool(tools.FileInfo, "file_info", "Show metadata for a file or folder by absolute path."),
        ];
        if (allowWrite)
        {
            toolCollection.Add(CreateTool(tools.WriteFile, "write_file", "Create or replace a UTF-8 file at an absolute path, up to 10 MB.", readOnly: false));
            toolCollection.Add(CreateTool(tools.CreateFolder, "create_folder", "Create a folder and any missing parents at an absolute path.", readOnly: false));
            toolCollection.Add(CreateTool(tools.Move, "move", "Move or rename a file or folder using absolute paths. The destination must be new.", readOnly: false));
        }

        if (images is not null)
        {
            new ImageFileTools(paths, images).AddTo(toolCollection, allowWrite);
        }

        return new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "files", Version = "1.0" },
            ToolCollection = toolCollection,
        };
    }

    internal static McpServerTool CreateTool(Delegate method, string name, string description, bool readOnly = true) =>
        McpServerTool.Create(method, new McpServerToolCreateOptions
        {
            Name = name,
            Description = description,
            ReadOnly = readOnly,
        });

    /// <summary>Runs a tool and turns the expected file failures into error results.</summary>
    internal static async ValueTask<CallToolResult> RunAsync(Func<ValueTask<CallToolResult>> operation, string ioErrorMessage)
    {
        try
        {
            return await operation();
        }
        catch (SharedPathAccess.PathRefusedException ex)
        {
            return TextResult(ex.Message, isError: true);
        }
        catch (DecoderFallbackException)
        {
            return TextResult("The file does not contain valid UTF-8 text.", isError: true);
        }
        catch (EncoderFallbackException)
        {
            return TextResult("The content cannot be encoded as UTF-8 text.", isError: true);
        }
        catch (ArgumentException)
        {
            return TextResult("Use a valid absolute file or folder path.", isError: true);
        }
        catch (FileNotFoundException)
        {
            return TextResult("The file or folder does not exist.", isError: true);
        }
        catch (UnauthorizedAccessException)
        {
            return TextResult("Windows denied access to the file or folder.", isError: true);
        }
        catch (IOException)
        {
            return TextResult(ioErrorMessage, isError: true);
        }
    }

    internal static CallToolResult TextResult(string text, bool isError = false) => new()
    {
        IsError = isError,
        Content = [new TextContentBlock { Text = text }],
    };

    private sealed class FileTools(SharedFolders folders, SharedPathAccess paths)
    {
        private const int MaxFileBytes = 10 * 1024 * 1024;
        private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true);
        private readonly SharedPathAccess _paths = paths;

        public ValueTask<CallToolResult> ListFolder(string path, CancellationToken cancellationToken) => ExecuteAsync(() =>
        {
            if (path == "")
            {
                return ValueTask.FromResult(string.Join('\n', folders.Roots));
            }

            using var folder = _paths.Open(path, Access.ListDirectory, out _);
            RequireDirectory(File.GetAttributes(folder));
            var names = EnumerateDirectory(folder, cancellationToken).Select(entry => entry.Name);
            return ValueTask.FromResult(string.Join('\n', names));
        });

        public ValueTask<CallToolResult> ReadFile(string path, CancellationToken cancellationToken) => ExecuteAsync(async () =>
        {
            using var file = _paths.Open(path, Access.ReadFile, out _);
            if (File.GetAttributes(file).HasFlag(FileAttributes.Directory))
            {
                throw new SharedPathAccess.PathRefusedException("The path must name a file.");
            }

            using var stream = new FileStream(file, FileAccess.Read);
            var length = stream.Length;
            if (length > MaxFileBytes)
            {
                throw new SharedPathAccess.PathRefusedException("Files over 10 MB cannot be read.");
            }

            // Reserve one extra byte to detect a file that grows after the length check.
            var bytes = new byte[(int)length + 1];
            var count = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, cancellationToken);
            if (count > MaxFileBytes)
            {
                throw new SharedPathAccess.PathRefusedException("Files over 10 MB cannot be read.");
            }

            if (count > length)
            {
                throw new SharedPathAccess.PathRefusedException("The file changed while it was being read. Try again.");
            }

            var text = bytes.AsSpan(0, count);
            return Utf8.GetString(text.StartsWith(Utf8.Preamble) ? text[Utf8.Preamble.Length..] : text);
        });

        public ValueTask<CallToolResult> SearchFiles(string path, string pattern, CancellationToken cancellationToken) =>
            ExecuteAsync(() => ValueTask.FromResult(Search(path, pattern, cancellationToken)));

        private string Search(string path, string pattern, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(pattern) || pattern.AsSpan().IndexOfAny("\\/:\0") >= 0)
            {
                throw new SharedPathAccess.PathRefusedException("Use a file-name wildcard such as *.txt.");
            }

            using var start = _paths.Open(path, Access.ListDirectory, out var startPath);
            RequireDirectory(File.GetAttributes(start));

            var matches = new List<string>();
            var visited = new HashSet<string>(StringComparer.Ordinal) { startPath };
            var pending = new Stack<string>();
            SearchDirectory(start, startPath);

            while (pending.TryPop(out var next))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (visited.Contains(next))
                {
                    continue;
                }

                using var directory = OpenDiscoveredEntry(next, Access.ListDirectory, out var finalPath);
                if (directory is not null && File.GetAttributes(directory).HasFlag(FileAttributes.Directory) && visited.Add(finalPath))
                {
                    SearchDirectory(directory, finalPath);
                }
            }

            return string.Join('\n', matches);

            void SearchDirectory(SafeFileHandle directory, string finalPath)
            {
                foreach (var entry in EnumerateDirectory(directory, cancellationToken))
                {
                    var entryPath = Path.Combine(finalPath, entry.Name);
                    if (entry.Attributes.HasFlag(FileAttributes.Directory))
                    {
                        pending.Push(entryPath);
                        continue;
                    }

                    if (FileSystemName.MatchesSimpleExpression(pattern, entry.Name) && IsSearchableFile(entry, entryPath))
                    {
                        matches.Add(entryPath);
                    }
                }
            }
        }

        private bool IsSearchableFile(DirectoryEntry entry, string path)
        {
            if (!entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return true;
            }

            using var file = OpenDiscoveredEntry(path, Access.Metadata, out _);
            return file is not null && !File.GetAttributes(file).HasFlag(FileAttributes.Directory);
        }

        private SafeFileHandle? OpenDiscoveredEntry(string path, Access access, out string finalPath)
        {
            try
            {
                return _paths.Open(path, access, out finalPath);
            }
            catch (Exception ex) when (ex is SharedPathAccess.PathRefusedException or FileNotFoundException)
            {
                // A discovered entry can be an out-of-share link or disappear during the search.
                finalPath = string.Empty;
                return null;
            }
        }

        public ValueTask<CallToolResult> FileInfo(string path) => ExecuteAsync(() =>
        {
            using var entry = _paths.Open(path, Access.Metadata, out var finalPath);
            var modified = File.GetLastWriteTimeUtc(entry);
            var text = File.GetAttributes(entry).HasFlag(FileAttributes.Directory)
                ? $"Folder: {finalPath}\nLast modified: {modified:O}"
                : $"File: {finalPath}\nSize: {RandomAccess.GetLength(entry)} bytes\nLast modified: {modified:O}";
            return ValueTask.FromResult(text);
        });

        public ValueTask<CallToolResult> WriteFile(string path, string content, CancellationToken cancellationToken) =>
            ExecuteAsync(() =>
            {
                if (content is null)
                {
                    throw new SharedPathAccess.PathRefusedException("Text content is required.");
                }

                if (Utf8.GetByteCount(content) > MaxFileBytes)
                {
                    throw new SharedPathAccess.PathRefusedException("Content over 10 MB cannot be written.");
                }

                var bytes = Utf8.GetBytes(content);
                var target = _paths.ResolveForMutation(path);
                using var parent = target.OpenParent();
                cancellationToken.ThrowIfCancellationRequested();
                using var file = parent.OpenFileForWrite(target.Name);
                RandomAccess.Write(file, bytes, fileOffset: 0);
                RandomAccess.SetLength(file, bytes.Length);
                return ValueTask.FromResult($"Wrote {target.FullPath}");
            }, ioErrorMessage: "Windows could not write the file.");

        public ValueTask<CallToolResult> CreateFolder(string path, CancellationToken cancellationToken) => ExecuteAsync(() =>
        {
            var target = _paths.ResolveForMutation(path);
            cancellationToken.ThrowIfCancellationRequested();
            using var folder = MutationDirectory.Open(target.ExistingPath);
            foreach (var name in target.MissingNames)
            {
                folder.CreateChild(name);
            }

            return ValueTask.FromResult($"Created folder {target.FullPath}");
        }, ioErrorMessage: "Windows could not create the folder.");

        public ValueTask<CallToolResult> Move(string source, string destination, CancellationToken cancellationToken) =>
            ExecuteAsync(() =>
            {
                var origin = _paths.ResolveForMutation(source, allowMissing: false);
                var target = _paths.ResolveForMutation(destination, requireNew: true);
                using var targetParent = target.OpenParent();
                using var originParent = origin.OpenParent();
                cancellationToken.ThrowIfCancellationRequested();
                using var entry = originParent.OpenForMove(origin.Name);
                targetParent.MoveHere(entry, target.Name);
                return ValueTask.FromResult($"Moved {origin.FullPath} to {target.FullPath}");
            }, ioErrorMessage: "Windows could not move the file or folder.");

        private static void RequireDirectory(FileAttributes attributes)
        {
            if (!attributes.HasFlag(FileAttributes.Directory))
            {
                throw new SharedPathAccess.PathRefusedException("The path must name a folder.");
            }
        }

        private static ValueTask<CallToolResult> ExecuteAsync(
            Func<ValueTask<string>> operation, string ioErrorMessage = "Windows could not read the file or folder.") =>
            RunAsync(async () => TextResult(await operation()), ioErrorMessage);
    }
}
