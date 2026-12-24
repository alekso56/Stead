using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Rmb.Bridge.Images;

/// <summary>Where an opened file or folder really is, with every link resolved.</summary>
internal static class RealPath
{
    private const uint ListFolderAndReadAttributes = 0x01 | 0x80; // FILE_LIST_DIRECTORY | FILE_READ_ATTRIBUTES
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000;
    private const int FileNotFound = 2;
    private const int PathNotFound = 3;

    /// <summary>Opens a folder, following links. It can't be renamed or deleted while the handle is open.</summary>
    public static SafeFileHandle OpenFolder(string path)
    {
        // The extended prefix also allows long paths.
        var extended = path.StartsWith(@"\\", StringComparison.Ordinal) ? path : @"\\?\" + path;
        var handle = CreateFile(extended, ListFolderAndReadAttributes, FileShare.ReadWrite, IntPtr.Zero, OpenExisting,
            BackupSemantics, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw CreateIoError(error);
        }

        return handle;
    }

    /// <summary>The path Windows gives the opened handle, in its extended form (\\?\C:\...).</summary>
    public static string Of(SafeFileHandle handle)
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
                return path.ToString();
            }

            path.EnsureCapacity(checked((int)length + 1));
        }
    }

    private static IOException CreateIoError(int error) => error is FileNotFound or PathNotFound
        ? new FileNotFoundException("The file or folder does not exist.")
        : new IOException(new Win32Exception(error).Message);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, IntPtr securityAttributes,
        uint creationDisposition, uint flags, IntPtr templateFile);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint capacity, uint flags);
}
