using Microsoft.Win32.SafeHandles;

namespace Rmb.Host.Servers;

internal sealed class StdioServerProcess(
    int id, SafeFileHandle job, Stream input, Stream output)
{
    private static readonly TimeSpan ShutdownGrace = TimeSpan.FromSeconds(5);
    private readonly object _lock = new();
    private readonly TaskCompletionSource _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<string?> _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _requestedStop;
    private bool _memoryLimitReached;

    internal int Id { get; } = id;
    internal Stream Input { get; } = input;
    internal Stream Output { get; } = output;
    internal Task<string?> Stopped => _stopped.Task;

    internal void WatchExit(SafeWaitHandle handle, Action reportExit)
    {
        // The process handle is a reliable exit signal even if a job packet is dropped.
        var waitHandle = new ProcessWaitHandle { SafeWaitHandle = handle };
        _ = ThreadPool.UnsafeRegisterWaitForSingleObject(waitHandle, (_, _) =>
        {
            waitHandle.Dispose();
            _exited.TrySetResult();
            reportExit();
        }, null, Timeout.Infinite, executeOnlyOnce: true);
    }

    internal void StopForMemory()
    {
        lock (_lock)
        {
            _memoryLimitReached |= !_requestedStop;
            job.Dispose();
        }
    }

    internal void AbortStartup()
    {
        lock (_lock)
        {
            _requestedStop = true;
            job.Dispose();
        }
    }

    internal void FinishMonitoring(bool shuttingDown)
    {
        lock (_lock)
        {
            job.Dispose();
            var reason = _memoryLimitReached ? "memory" : _requestedStop ? null : "exited";
            _stopped.TrySetResult(shuttingDown ? null : reason);
        }
    }

    internal async Task StopAsync(bool allowGracefulExit)
    {
        lock (_lock)
        {
            _requestedStop |= !_exited.Task.IsCompleted;
        }

        try
        {
            Input.Dispose();
            if (allowGracefulExit)
            {
                await _exited.Task.WaitAsync(ShutdownGrace).ConfigureAwait(false);
            }
        }
        catch (TimeoutException) when (allowGracefulExit)
        {
            // Closing the instance job below terminates the server and any descendants.
        }
        finally
        {
            lock (_lock)
            {
                job.Dispose();
            }

            await _exited.Task.ConfigureAwait(false);
            Output.Dispose();
        }
    }

    private sealed class ProcessWaitHandle : WaitHandle;
}
