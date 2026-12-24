using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using static Rmb.Host.Files.WindowsFileSystem;

namespace Rmb.Host.Files;

/// <summary>Keeps a resolved directory and its ancestors in place during a filesystem mutation.</summary>
internal sealed class MutationDirectory : IDisposable
{
    private const uint FileOpen = 1;
    private const uint FileCreate = 2;
    private const uint FileOpenIf = 3;
    private const uint FileDirectoryFile = 0x00000001;
    private const uint FileNonDirectoryFile = 0x00000040;
    private const uint FileSynchronousIoNonalert = 0x00000020;
    private const uint FileOpenReparsePoint = 0x00200000;
    private const uint Synchronize = 0x00100000;
    private const uint Delete = 0x00010000;
    private const uint GenericWrite = 0x40000000;
    private const uint ObjectCaseInsensitive = 0x40;
    private const int FileRenameInformation = 10;
    private const int ErrorFileExists = 80;
    private const int ErrorAlreadyExists = 183;

    private readonly List<SafeFileHandle> _ancestors = [];
    private SafeFileHandle Current => _ancestors[^1];

    internal static MutationDirectory Open(string canonicalPath)
    {
        var root = Path.GetPathRoot(canonicalPath)!;
        var directory = new MutationDirectory();
        try
        {
            directory._ancestors.Add(WindowsFileSystem.Open(root, Access.TraverseDirectory, sharing: FileShare.ReadWrite));
            RequireOrdinaryEntry(directory.Current);
            foreach (var name in canonicalPath[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                directory.OpenChildDirectory(name, FileOpen);
            }

            if (!string.Equals(GetFinalPath(directory.Current), canonicalPath, StringComparison.Ordinal))
            {
                throw ChangedPath();
            }

            return directory;
        }
        catch
        {
            directory.Dispose();
            throw;
        }
    }

    internal void CreateChild(string name) => OpenChildDirectory(name, FileOpenIf);

    internal SafeFileHandle OpenFileForWrite(string name) =>
        OpenRelative(name, GenericWrite | (uint)Access.Metadata, FileShare.Read, FileOpenIf, FileNonDirectoryFile);

    /// <summary>Creates a file in one step and refuses a name that is already taken.</summary>
    internal SafeFileHandle CreateNewFile(string name)
    {
        try
        {
            return OpenRelative(name, GenericWrite | (uint)Access.Metadata, FileShare.Read, FileCreate, FileNonDirectoryFile);
        }
        catch (IOException exception) when (exception.InnerException is Win32Exception
        {
            NativeErrorCode: ErrorFileExists or ErrorAlreadyExists,
        })
        {
            throw new SharedPathAccess.PathRefusedException("The file already exists. Set replace to true to replace it.");
        }
    }

    internal SafeFileHandle OpenForMove(string name) =>
        OpenRelative(name, Delete | (uint)Access.Metadata, FileShare.ReadWrite, FileOpen, options: 0);

    internal void MoveHere(SafeFileHandle source, string name)
    {
        var encodedName = Encoding.Unicode.GetBytes(name + '\0');
        var nameOffset = (int)Marshal.OffsetOf<RenameInfo>(nameof(RenameInfo.FirstNameCharacter));
        var length = Math.Max(Marshal.SizeOf<RenameInfo>(), nameOffset + encodedName.Length);
        var buffer = Marshal.AllocHGlobal(length);
        try
        {
            Marshal.StructureToPtr(new RenameInfo
            {
                RootDirectory = Current.DangerousGetHandle(),
                FileNameLength = (uint)(encodedName.Length - sizeof(char)),
            }, buffer, fDeleteOld: false);
            Marshal.Copy(encodedName, 0, buffer + nameOffset, encodedName.Length);
            var status = NtSetInformationFile(source, out _, buffer, (uint)length, FileRenameInformation);
            GC.KeepAlive(Current);
            if (status < 0)
            {
                var error = (int)RtlNtStatusToDosError(status);
                throw error is ErrorFileExists or ErrorAlreadyExists
                    ? new SharedPathAccess.PathRefusedException("The destination already exists.")
                    : new SharedPathAccess.PathRefusedException($"Windows could not move the file or folder. {new Win32Exception(error).Message}");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public void Dispose()
    {
        for (var index = _ancestors.Count - 1; index >= 0; index--)
        {
            _ancestors[index].Dispose();
        }

        _ancestors.Clear();
    }

    private void OpenChildDirectory(string name, uint disposition) =>
        _ancestors.Add(OpenRelative(name, (uint)Access.TraverseDirectory, FileShare.ReadWrite, disposition, FileDirectoryFile));

    private SafeFileHandle OpenRelative(string name, uint access, FileShare share, uint disposition, uint options)
    {
        if (name.Length == 0 || name is "." or ".." || name.AsSpan().IndexOfAny('\\', '/', ':') >= 0)
        {
            throw new ArgumentException("A single file or folder name is required.", nameof(name));
        }

        var nameBuffer = Marshal.StringToHGlobalUni(name);
        var unicodeString = Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeString>());
        try
        {
            var length = checked((ushort)(name.Length * sizeof(char)));
            Marshal.StructureToPtr(new UnicodeString { Length = length, MaximumLength = length, Buffer = nameBuffer },
                unicodeString, fDeleteOld: false);
            var attributes = new ObjectAttributes
            {
                Length = Marshal.SizeOf<ObjectAttributes>(),
                RootDirectory = Current.DangerousGetHandle(),
                ObjectName = unicodeString,
                Attributes = ObjectCaseInsensitive,
            };

            // Open exactly one component relative to the pinned directory, without following a replacement link.
            var status = NtCreateFile(out var handle, access | Synchronize, in attributes, out _, IntPtr.Zero,
                fileAttributes: 0, share, disposition, options | FileSynchronousIoNonalert | FileOpenReparsePoint, IntPtr.Zero, 0);
            GC.KeepAlive(Current);
            if (status < 0)
            {
                handle.Dispose();
                throw CreateIoError((int)RtlNtStatusToDosError(status));
            }

            try
            {
                RequireOrdinaryEntry(handle);
                return handle;
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(unicodeString);
            Marshal.FreeHGlobal(nameBuffer);
        }
    }

    private static void RequireOrdinaryEntry(SafeFileHandle handle)
    {
        if (File.GetAttributes(handle).HasFlag(FileAttributes.ReparsePoint))
        {
            throw ChangedPath();
        }
    }

    private static SharedPathAccess.PathRefusedException ChangedPath() =>
        new("The file or folder changed while it was being opened. Try again.");

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributes
    {
        public int Length;
        public IntPtr RootDirectory;
        public IntPtr ObjectName;
        public uint Attributes;
        public IntPtr SecurityDescriptor;
        public IntPtr SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock
    {
        public IntPtr Status;
        public UIntPtr Information;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RenameInfo
    {
        public uint Flags;
        public IntPtr RootDirectory;
        public uint FileNameLength;
        public char FirstNameCharacter;
    }

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtCreateFile(out SafeFileHandle file, uint desiredAccess, in ObjectAttributes objectAttributes,
        out IoStatusBlock ioStatusBlock, IntPtr allocationSize, uint fileAttributes, FileShare shareAccess,
        uint createDisposition, uint createOptions, IntPtr eaBuffer, uint eaLength);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern uint RtlNtStatusToDosError(int status);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtSetInformationFile(SafeFileHandle file, out IoStatusBlock ioStatusBlock,
        IntPtr information, uint size, int informationClass);
}
