using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Rmb.Host.Servers;

internal sealed partial class WindowsServerJob : IDisposable
{
    private const int JobObjectAssociateCompletionPortInformation = 7;
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JobObjectLimitProcessMemory = 0x00000100;
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;
    private const uint JobObjectMsgProcessMemoryLimit = 9;
    private const uint RootExited = uint.MaxValue;
    private const int WaitTimeout = 258;
    private const uint MonitorPollMilliseconds = 1000;

    private readonly object _lock = new();
    private readonly Dictionary<nuint, StdioServerProcess> _servers = [];
    private readonly SafeFileHandle _job;
    private readonly SafeFileHandle _port;
    private readonly Task _monitor;
    private nuint _nextKey;
    private bool _closed;

    internal WindowsServerJob()
    {
        _job = CreateJob(processMemoryLimit: 0);
        _port = CreateIoCompletionPort(-1, 0, 0, 1);
        if (_port.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            _port.Dispose();
            _job.Dispose();
            throw new Win32Exception(error);
        }

        _monitor = Task.Factory.StartNew(Monitor, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    internal StdioServerProcess Start(ConfiguredServer server)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(server.MemoryLimitMb);
        var memoryLimit = checked((nuint)server.MemoryLimitMb * 1024 * 1024);

        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            // Windows stores one per-process limit per job. Nest a job per instance so limits
            // are independent and each server's descendants can be stopped with it.
            var key = checked(++_nextKey);
            var childJob = CreateJob(memoryLimit);
            AnonymousPipeServerStream? input = null;
            AnonymousPipeServerStream? output = null;
            SafeWaitHandle? processHandle = null;
            try
            {
                AssociatePort(childJob, key);
                input = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
                output = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
                var process = WindowsProcessLauncher.Start(server, _job, childJob,
                    input.ClientSafePipeHandle, output.ClientSafePipeHandle);
                processHandle = process.Handle;
                input.DisposeLocalCopyOfClientHandle();
                output.DisposeLocalCopyOfClientHandle();

                var started = new StdioServerProcess(process.Id, childJob, input, output);
                _servers.Add(key, started);
                started.WatchExit(processHandle, () => ReportExit(key));
                return started;
            }
            catch
            {
                _servers.Remove(key);
                childJob.Dispose();
                processHandle?.Dispose();
                input?.Dispose();
                output?.Dispose();
                throw;
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            CloseJobs();
            if (!_port.IsClosed && !PostQueuedCompletionStatus(_port, 0, 0, 0))
            {
                Trace.TraceError("Could not wake the configured server job monitor (Windows error {0}).", Marshal.GetLastPInvokeError());
            }
        }

        _monitor.GetAwaiter().GetResult();
        _port.Dispose();
    }

    private void CloseJobs()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        foreach (var server in _servers.Values)
        {
            server.FinishMonitoring(shuttingDown: true);
        }

        _servers.Clear();
        _job.Dispose();
    }

    private void ReportExit(nuint key)
    {
        lock (_lock)
        {
            if (!_closed && !PostQueuedCompletionStatus(_port, RootExited, key, 0))
            {
                Trace.TraceError("Could not queue the configured server exit (Windows error {0}).", Marshal.GetLastPInvokeError());
                FinishServer(key);
            }
        }
    }

    private void Monitor()
    {
        while (true)
        {
            var received = GetQueuedCompletionStatus(_port, out var message, out var key, out _, MonitorPollMilliseconds);
            var error = received ? 0 : Marshal.GetLastPInvokeError();
            lock (_lock)
            {
                if (_closed)
                {
                    return;
                }

                if (!received && error != WaitTimeout)
                {
                    Trace.TraceError("The configured server job monitor failed (Windows error {0}).", error);
                    CloseJobs();
                    return;
                }

                if (received && message == RootExited)
                {
                    FinishServer(key);
                }
                else if (received && message == JobObjectMsgProcessMemoryLimit && _servers.TryGetValue(key, out var server))
                {
                    server.StopForMemory();
                }
            }
        }
    }

    private void FinishServer(nuint key)
    {
        if (_servers.Remove(key, out var server))
        {
            server.FinishMonitoring(shuttingDown: false);
        }
    }

    private static SafeFileHandle CreateJob(nuint processMemoryLimit)
    {
        var job = CreateJobObject(0, 0);
        var limits = new ExtendedLimitInformation
        {
            BasicLimits = new BasicLimitInformation { LimitFlags = JobObjectLimitKillOnJobClose },
            ProcessMemoryLimit = processMemoryLimit,
        };
        if (processMemoryLimit != 0)
        {
            limits.BasicLimits.LimitFlags |= JobObjectLimitProcessMemory;
        }

        if (job.IsInvalid || !SetLimits(job, JobObjectExtendedLimitInformation,
                in limits, Marshal.SizeOf<ExtendedLimitInformation>()))
        {
            var error = Marshal.GetLastPInvokeError();
            job.Dispose();
            throw new Win32Exception(error);
        }

        return job;
    }

    private void AssociatePort(SafeFileHandle job, nuint key)
    {
        var association = new CompletionPortAssociation { Key = key, Port = _port.DangerousGetHandle() };
        if (!SetCompletionPort(job, JobObjectAssociateCompletionPortInformation,
                in association, Marshal.SizeOf<CompletionPortAssociation>()))
        {
            throw new Win32Exception();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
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
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CompletionPortAssociation
    {
        public nuint Key;
        public nint Port;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateJobObjectW", SetLastError = true)]
    private static partial SafeFileHandle CreateJobObject(nint attributes, nint name);

    [LibraryImport("kernel32.dll", EntryPoint = "SetInformationJobObject", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetLimits(SafeFileHandle job, int infoClass, in ExtendedLimitInformation info, int length);

    [LibraryImport("kernel32.dll", EntryPoint = "SetInformationJobObject", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetCompletionPort(SafeFileHandle job, int infoClass, in CompletionPortAssociation info, int length);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeFileHandle CreateIoCompletionPort(nint file, nint existingPort, nuint key, uint concurrency);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetQueuedCompletionStatus(SafeFileHandle port, out uint message, out nuint key, out nint value, uint milliseconds);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostQueuedCompletionStatus(SafeFileHandle port, uint message, nuint key, nint value);
}
