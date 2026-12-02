using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Rmb.Bridge.App;

/// <summary>Ends a hidden Bridge service that holds a data folder, so the Bridge app can take over (M3i-C1 §4).</summary>
public static class HiddenService
{
    public static async Task<bool> EndAsync(string dataDirectory, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Taking over the Bridge service requires Windows.");
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(timeout, TimeSpan.Zero);
        cancellationToken.ThrowIfCancellationRequested();

        uint processId;
        using (var pipe = new NamedPipeClientStream(".", BridgePipe.NameFor(dataDirectory), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            try
            {
                await pipe.ConnectAsync(150, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return false;
            }

            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out processId))
            {
                return false;
            }
        }

        if (processId == Environment.ProcessId)
        {
            return false;
        }

        Process process;
        try
        {
            process = Process.GetProcessById(checked((int)processId));
        }
        catch (ArgumentException)
        {
            // The pipe server already exited before its process could be opened.
            return false;
        }

        using (process)
        {
            try
            {
                // Keep the verified process handle open through termination, even if its PID is reused.
                _ = process.Handle;
                if (!string.Equals(Path.GetFileName(process.MainModule?.FileName), "Rmb.Bridge.exe", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            catch (Win32Exception)
            {
                // Access restrictions can prevent identification; leave an unverified process alone.
                return false;
            }
            catch (InvalidOperationException)
            {
                // The pipe server exited before its executable could be identified.
                return false;
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                process.Kill();
            }
            catch (InvalidOperationException) when (process.HasExited)
            {
                // The identified service ended during inspection; nothing was terminated.
                return false;
            }

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(timeout);
            try
            {
                await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
                while (true)
                {
                    deadline.Token.ThrowIfCancellationRequested();
                    try
                    {
                        using var serviceLock = new FileStream(Path.Combine(dataDirectory, "serve.lock"),
                            FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
                        return true;
                    }
                    catch (IOException exception) when ((exception.HResult & 0xffff) is 32 or 33)
                    {
                        // A sharing or lock violation can persist briefly after the process exits.
                    }
                    await Task.Delay(TimeSpan.FromMilliseconds(50), deadline.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return false;
            }
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);
}
