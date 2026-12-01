using System.Collections;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Rmb.Host.Servers;

internal static partial class WindowsProcessLauncher
{
    private const uint UseStandardHandles = 0x00000100;
    private const uint CreateUnicodeEnvironment = 0x00000400;
    private const uint ExtendedStartupInfoPresent = 0x00080000;
    private const uint CreateNoWindow = 0x08000000;
    private const int ErrorInsufficientBuffer = 122;
    private const int HandleListAttribute = 0x00020002;
    private const int JobListAttribute = 0x0002000D;
    private const uint GenericWrite = 0x40000000;
    private const uint ShareReadWrite = 3;
    private const uint OpenExisting = 3;

    internal static unsafe (SafeWaitHandle Handle, int Id) Start(
        ConfiguredServer server, SafeFileHandle supervisorJob, SafeFileHandle serverJob,
        SafePipeHandle stdin, SafePipeHandle stdout)
    {
        var commandLine = BuildCommandLine(server.Command, server.Args);
        var environment = BuildEnvironment(server.Env);
        if (server.WorkingDirectory?.Contains('\0') == true)
        {
            throw new ArgumentException("Invalid working directory.");
        }

        var workingDirectory = string.IsNullOrEmpty(server.WorkingDirectory) ? null : server.WorkingDirectory;

        var security = new SecurityAttributes { Length = sizeof(SecurityAttributes), InheritHandle = 1 };
        using var stderr = CreateFile("NUL", GenericWrite, ShareReadWrite, in security, OpenExisting, 0, 0);
        if (stderr.IsInvalid)
        {
            throw new Win32Exception();
        }

        nuint size = 0;
        _ = InitializeProcThreadAttributeList(0, 2, 0, ref size);
        var error = Marshal.GetLastPInvokeError();
        if (error != ErrorInsufficientBuffer)
        {
            throw new Win32Exception(error);
        }

        var attributes = (nint)NativeMemory.Alloc(size);
        try
        {
            if (!InitializeProcThreadAttributeList(attributes, 2, 0, ref size))
            {
                throw new Win32Exception();
            }

            try
            {
                var stdHandles = stackalloc nint[] { stdin.DangerousGetHandle(), stdout.DangerousGetHandle(), stderr.DangerousGetHandle() };
                var jobs = stackalloc nint[] { supervisorJob.DangerousGetHandle(), serverJob.DangerousGetHandle() };
                SetAttribute(attributes, HandleListAttribute, stdHandles, 3);
                // Assign both jobs before the child can run, in parent-to-child order.
                SetAttribute(attributes, JobListAttribute, jobs, 2);
                var startup = new StartupInfo
                {
                    Size = sizeof(StartupInfo),
                    Flags = UseStandardHandles,
                    StandardInput = stdHandles[0],
                    StandardOutput = stdHandles[1],
                    StandardError = stdHandles[2],
                    AttributeList = attributes,
                };

                fixed (char* commandBuffer = commandLine)
                fixed (char* environmentBuffer = environment)
                {
                    if (!CreateProcess(null, commandBuffer, 0, 0, inheritHandles: true,
                            ExtendedStartupInfoPresent | CreateNoWindow | CreateUnicodeEnvironment,
                            environmentBuffer, workingDirectory, in startup, out var process))
                    {
                        throw new Win32Exception();
                    }

                    using var thread = new SafeWaitHandle(process.Thread, ownsHandle: true);
                    return (new SafeWaitHandle(process.Process, ownsHandle: true), process.ProcessId);
                }
            }
            finally
            {
                DeleteProcThreadAttributeList(attributes);
            }
        }
        finally
        {
            GC.KeepAlive(stdin);
            GC.KeepAlive(stdout);
            GC.KeepAlive(stderr);
            GC.KeepAlive(supervisorJob);
            GC.KeepAlive(serverJob);
            NativeMemory.Free((void*)attributes);
        }
    }

    private static unsafe void SetAttribute(nint list, nuint attribute, nint* values, int count)
    {
        if (!UpdateProcThreadAttribute(list, 0, attribute, values, (nuint)(count * sizeof(nint)), 0, 0))
        {
            throw new Win32Exception();
        }
    }

    private static char[] BuildCommandLine(string? command, string[]? arguments)
    {
        if (string.IsNullOrWhiteSpace(command) || command.AsSpan().ContainsAny('"', '\0'))
        {
            throw new ArgumentException("Invalid executable name.");
        }

        var line = new StringBuilder().Append('"').Append(command).Append('"');
        foreach (var argument in arguments ?? [])
        {
            if (argument is null || argument.Contains('\0'))
            {
                throw new ArgumentException("Invalid process argument.");
            }

            line.Append(' ');
            if (argument.Length > 0 && !argument.AsSpan().ContainsAny(' ', '\t', '"'))
            {
                line.Append(argument);
                continue;
            }

            // The Windows argv parser treats backslashes before a quote as escapes.
            line.Append('"');
            var backslashes = 0;
            foreach (var character in argument)
            {
                if (character == '\\')
                {
                    backslashes++;
                    continue;
                }

                if (character == '"')
                {
                    line.Append('\\', backslashes + 1);
                }

                line.Append('\\', backslashes).Append(character);
                backslashes = 0;
            }

            line.Append('\\', backslashes * 2).Append('"');
        }

        return line.Append('\0').ToString().ToCharArray();
    }

    private static string? BuildEnvironment(Dictionary<string, string>? overrides)
    {
        if (overrides is null || overrides.Count == 0)
        {
            return null;
        }

        var variables = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            variables.Add((string)entry.Key, (string)entry.Value!);
        }

        foreach (var (name, value) in overrides)
        {
            if (name.Length == 0 || name.AsSpan().ContainsAny('=', '\0') || value is null || value.Contains('\0'))
            {
                throw new ArgumentException("Invalid environment variable.");
            }

            variables[name] = value;
        }

        var block = new StringBuilder();
        foreach (var (name, value) in variables)
        {
            block.Append(name).Append('=').Append(value).Append('\0');
        }

        return block.Append('\0').ToString();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public nint SecurityDescriptor;
        public int InheritHandle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public nint Reserved;
        public nint Desktop;
        public nint Title;
        public uint X;
        public uint Y;
        public uint XSize;
        public uint YSize;
        public uint XCountChars;
        public uint YCountChars;
        public uint FillAttribute;
        public uint Flags;
        public ushort ShowWindow;
        public ushort ReservedCount;
        public nint ReservedBytes;
        public nint StandardInput;
        public nint StandardOutput;
        public nint StandardError;
        public nint AttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process;
        public nint Thread;
        public int ProcessId;
        public int ThreadId;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint shareMode,
        in SecurityAttributes security, uint creationDisposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool InitializeProcThreadAttributeList(nint attributes, int attributeCount, int flags, ref nuint size);

    [LibraryImport("kernel32.dll")]
    private static partial void DeleteProcThreadAttributeList(nint attributes);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool UpdateProcThreadAttribute(nint list, uint flags, nuint attribute, nint* value,
        nuint size, nint previousValue, nint returnSize);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateProcessW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool CreateProcess(string? application, char* commandLine, nint processAttributes,
        nint threadAttributes, [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint flags, char* environment,
        string? workingDirectory, in StartupInfo startup, out ProcessInformation process);
}
