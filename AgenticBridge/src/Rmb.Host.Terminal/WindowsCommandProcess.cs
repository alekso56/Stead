using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Rmb.Host.Terminal;

internal sealed class WindowsCommandProcess : IDisposable
{
    private const int JobBasicAccountingInformation = 1;
    private const int JobExtendedLimitInformation = 9;
    private const uint KillOnJobClose = 0x00002000;
    private const uint UseStandardHandles = 0x00000100;
    private const uint ExtendedStartupInfoPresent = 0x00080000;
    private const uint CreateNoWindow = 0x08000000;
    private const int ErrorInsufficientBuffer = 122;
    private static readonly IntPtr HandleListAttribute = new(0x00020002);
    private static readonly IntPtr JobListAttribute = new(0x0002000D);
    private readonly SafeFileHandle _job;
    private readonly SafeProcessHandle _process;

    private WindowsCommandProcess(SafeFileHandle job, SafeProcessHandle process)
    {
        _job = job;
        _process = process;
    }

    internal static WindowsCommandProcess Start(
        string executable, string arguments, string workingDirectory, SafePipeHandle input, SafePipeHandle output)
    {
        var job = CreateJobObject(IntPtr.Zero, null);
        if (job.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            job.Dispose();
            throw new Win32Exception(error);
        }

        try
        {
            var limits = new ExtendedLimitInformation { BasicLimits = new BasicLimitInformation { LimitFlags = KillOnJobClose } };
            if (!SetInformationJobObject(job, JobExtendedLimitInformation, in limits, Marshal.SizeOf<ExtendedLimitInformation>()))
            {
                throw new Win32Exception();
            }

            return new WindowsCommandProcess(job, CreateInJob(executable, arguments, workingDirectory, job, input, output));
        }
        catch
        {
            job.Dispose();
            throw;
        }
    }

    internal async Task WaitForExitAsync(CancellationToken cancellationToken)
    {
        using var waitHandle = new ProcessWaitHandle
        {
            SafeWaitHandle = new SafeWaitHandle(_process.DangerousGetHandle(), ownsHandle: false),
        };
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = ThreadPool.RegisterWaitForSingleObject(waitHandle, static (state, _) =>
            ((TaskCompletionSource)state!).SetResult(), exited, Timeout.Infinite, executeOnlyOnce: true);
        try
        {
            await exited.Task.WaitAsync(cancellationToken);
        }
        finally
        {
            registration.Unregister(null);
            GC.KeepAlive(_process);
        }
    }

    internal int GetExitCode()
    {
        if (!GetExitCodeProcess(_process, out var exitCode))
        {
            throw new Win32Exception();
        }

        return unchecked((int)exitCode);
    }

    internal async Task StopTreeAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (GetActiveProcessCount() == 0)
            {
                return;
            }

            if (!TerminateJobObject(_job, exitCode: 1))
            {
                throw new Win32Exception();
            }

            while (GetActiveProcessCount() != 0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(15), cancellationToken);
            }
        }
        finally
        {
            _job.Dispose();
        }
    }

    public void Dispose()
    {
        _job.Dispose();
        _process.Dispose();
    }

    private uint GetActiveProcessCount()
    {
        if (!QueryInformationJobObject(_job, JobBasicAccountingInformation, out var accounting,
                Marshal.SizeOf<BasicAccountingInformation>(), IntPtr.Zero))
        {
            throw new Win32Exception();
        }

        return accounting.ActiveProcesses;
    }

    private static SafeProcessHandle CreateInJob(
        string executable, string arguments, string workingDirectory, SafeFileHandle job, SafePipeHandle input, SafePipeHandle output)
    {
        var size = UIntPtr.Zero;
        _ = InitializeProcThreadAttributeList(IntPtr.Zero, attributeCount: 2, flags: 0, ref size);
        var error = Marshal.GetLastPInvokeError();
        if (error != ErrorInsufficientBuffer)
        {
            throw new Win32Exception(error);
        }

        var attributes = Marshal.AllocHGlobal(checked((int)size));
        var handles = IntPtr.Zero;
        try
        {
            handles = Marshal.AllocHGlobal(3 * IntPtr.Size);
            Marshal.WriteIntPtr(handles, 0, input.DangerousGetHandle());
            Marshal.WriteIntPtr(handles, IntPtr.Size, output.DangerousGetHandle());
            Marshal.WriteIntPtr(handles, 2 * IntPtr.Size, job.DangerousGetHandle());

            if (!InitializeProcThreadAttributeList(attributes, attributeCount: 2, flags: 0, ref size))
            {
                throw new Win32Exception();
            }

            try
            {
                // Assign the job at creation, before the shell can launch a descendant.
                SetStartupAttribute(attributes, HandleListAttribute, handles, handleCount: 2);
                SetStartupAttribute(attributes, JobListAttribute, handles + 2 * IntPtr.Size, handleCount: 1);
                var startup = new StartupInfo
                {
                    Size = Marshal.SizeOf<StartupInfo>(),
                    Flags = UseStandardHandles,
                    StandardInput = input.DangerousGetHandle(),
                    StandardOutput = output.DangerousGetHandle(),
                    StandardError = output.DangerousGetHandle(),
                    AttributeList = attributes,
                };
                var commandLine = new StringBuilder($"\"{executable}\" {arguments}");
                if (!CreateProcess(executable, commandLine, IntPtr.Zero, IntPtr.Zero, inheritHandles: true,
                        ExtendedStartupInfoPresent | CreateNoWindow, IntPtr.Zero, workingDirectory, in startup, out var process))
                {
                    throw new Win32Exception();
                }

                using var thread = new SafeWaitHandle(process.Thread, ownsHandle: true);
                return new SafeProcessHandle(process.Process, ownsHandle: true);
            }
            finally
            {
                DeleteProcThreadAttributeList(attributes);
            }
        }
        finally
        {
            GC.KeepAlive(input);
            GC.KeepAlive(output);
            GC.KeepAlive(job);
            Marshal.FreeHGlobal(handles);
            Marshal.FreeHGlobal(attributes);
        }
    }

    private static void SetStartupAttribute(IntPtr list, IntPtr attribute, IntPtr values, int handleCount)
    {
        if (!UpdateProcThreadAttribute(list, 0, attribute, values, (UIntPtr)(handleCount * IntPtr.Size), IntPtr.Zero, IntPtr.Zero))
        {
            throw new Win32Exception();
        }
    }

    private sealed class ProcessWaitHandle : WaitHandle;

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimitInformation
    {
        public BasicLimitInformation BasicLimits;
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicAccountingInformation
    {
        public long TotalUserTime;
        public long TotalKernelTime;
        public long ThisPeriodTotalUserTime;
        public long ThisPeriodTotalKernelTime;
        public uint TotalPageFaultCount;
        public uint TotalProcesses;
        public uint ActiveProcesses;
        public uint TotalTerminatedProcesses;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public IntPtr Reserved;
        public IntPtr Desktop;
        public IntPtr Title;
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
        public IntPtr ReservedBytes;
        public IntPtr StandardInput;
        public IntPtr StandardOutput;
        public IntPtr StandardError;
        public IntPtr AttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process;
        public IntPtr Thread;
        public uint ProcessId;
        public uint ThreadId;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr securityAttributes, string? name);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, in ExtendedLimitInformation info, int length);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryInformationJobObject(SafeFileHandle job, int infoClass, out BasicAccountingInformation info,
        int length, IntPtr returnLength);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateJobObject(SafeFileHandle job, uint exitCode);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr attributes, int attributeCount, int flags, ref UIntPtr size);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern void DeleteProcThreadAttributeList(IntPtr attributes);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, UIntPtr length,
        IntPtr previousValue, IntPtr returnSize);

    [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcess(string applicationName, StringBuilder commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint creationFlags, IntPtr environment,
        string currentDirectory, in StartupInfo startupInfo, out ProcessInformation processInformation);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint exitCode);
}
