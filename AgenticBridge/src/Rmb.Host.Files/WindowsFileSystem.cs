using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Rmb.Host.Files;

internal static class WindowsFileSystem
{
    internal enum Access : uint
    {
        Metadata = 0x80, // FILE_READ_ATTRIBUTES
        ListDirectory = Metadata | 0x01, // FILE_LIST_DIRECTORY
        TraverseDirectory = Metadata | 0x20, // FILE_TRAVERSE
        ReadFile = 0x80000000, // GENERIC_READ
    }

    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000;
    private const uint OpenReparsePoint = 0x00200000;
    private const int FileFullDirectoryInfo = 14;
    private const int NoMoreFiles = 18;

    internal static SafeFileHandle Open(string path, Access access, bool followLinks = false, FileShare? sharing = null)
    {
        var share = sharing ?? (access == Access.ReadFile ? FileShare.Read : FileShare.ReadWrite | FileShare.Delete);
        var flags = followLinks ? BackupSemantics : BackupSemantics | OpenReparsePoint;
        var handle = CreateFile(ToExtendedPath(path), access, share, IntPtr.Zero, OpenExisting, flags, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw CreateIoError(error);
        }

        return handle;
    }

    internal static string ToExtendedPath(string path) => path.StartsWith(@"\\", StringComparison.Ordinal)
        ? @"\\?\UNC\" + path[2..]
        : @"\\?\" + path;

    internal static string GetFinalPath(SafeFileHandle handle)
    {
        var path = new StringBuilder(512);
        while (true)
        {
            var length = GetFinalPathNameByHandle(handle, path, (uint)path.Capacity, flags: 0);
            if (length == 0)
            {
                throw CreateIoError(Marshal.GetLastPInvokeError());
            }

            if (length < path.Capacity)
            {
                return Path.TrimEndingDirectorySeparator(SharedPathAccess.RemoveExtendedPrefix(path.ToString()));
            }

            path.EnsureCapacity(checked((int)length + 1));
        }
    }

    // FILE_FULL_DIR_INFO is an array of variable-length records. The file name is UTF-16
    // and starts at byte 68, immediately after the fixed fields (including EaSize).
    internal static IEnumerable<DirectoryEntry> EnumerateDirectory(SafeFileHandle handle, CancellationToken cancellationToken)
    {
        const int attributesOffset = 56;
        const int nameLengthOffset = 60;
        const int nameOffset = 68;
        var buffer = new byte[16 * 1024];

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!GetFileInformationByHandleEx(handle, FileFullDirectoryInfo, buffer, (uint)buffer.Length))
            {
                var error = Marshal.GetLastPInvokeError();
                if (error == NoMoreFiles)
                {
                    yield break;
                }

                throw CreateIoError(error);
            }

            var offset = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var next = BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(offset));
                var nameLength = BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(offset + nameLengthOffset));
                var attributes = (FileAttributes)BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(offset + attributesOffset));
                var name = new string(MemoryMarshal.Cast<byte, char>(buffer.AsSpan(offset + nameOffset, nameLength)));
                if (name is not ("." or ".."))
                {
                    yield return new DirectoryEntry(name, attributes);
                }

                if (next == 0)
                {
                    break;
                }

                offset += next;
            }
        }
    }

    internal static Exception CreateIoError(int error) => error switch
    {
        2 or 3 => new FileNotFoundException("The file or folder does not exist."),
        5 => new UnauthorizedAccessException("Windows denied access to the file or folder."),
        _ => new IOException("Windows could not open or inspect the file or folder.", new Win32Exception(error)),
    };

    internal readonly record struct DirectoryEntry(string Name, FileAttributes Attributes);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, Access access, FileShare share, IntPtr securityAttributes,
        uint creationDisposition, uint flags, IntPtr templateFile);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint capacity, uint flags);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int informationClass, [Out] byte[] buffer, uint size);
}
