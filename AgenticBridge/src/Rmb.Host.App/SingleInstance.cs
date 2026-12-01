using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;

namespace Rmb.Host.App;

internal sealed class SingleInstance : IDisposable
{
    private readonly string _pipeName;
    private readonly Mutex _mutex;
    private readonly bool _ownsMutex;

    internal SingleInstance()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User?.Value ?? throw new InvalidOperationException("Windows did not identify the current user.");
        _pipeName = $"RemoteMcpBridge.Host.Open.{user}";
        _mutex = new Mutex(false, $@"Global\RemoteMcpBridge.Host.{user}");
        try
        {
            _ownsMutex = _mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            _ownsMutex = true;
        }
    }

    internal bool IsPrimary => _ownsMutex;

    internal void OpenPrimary()
    {
        using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
        pipe.Connect(5000);
        if (GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var processId))
        {
            // A foreground launch can grant its activation right to the process that owns the window.
            _ = AllowSetForegroundWindow(processId);
        }
        pipe.WriteByte(1);
    }

    internal async Task ListenAsync(Dispatcher dispatcher, Action open, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                using var pipe = new NamedPipeServerStream(_pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                if (await ReadOpenRequestAsync(pipe, cancellationToken).ConfigureAwait(false))
                {
                    await dispatcher.InvokeAsync(open, DispatcherPriority.Normal, cancellationToken).Task.ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The app is exiting.
        }
    }

    private static async Task<bool> ReadOpenRequestAsync(NamedPipeServerStream pipe, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        var request = new byte[1];
        try
        {
            return await pipe.ReadAsync(request, deadline.Token).ConfigureAwait(false) == 1 && request[0] == 1;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // A client connected without sending an activation request.
            return false;
        }
        catch (IOException) when (!pipe.IsConnected)
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_ownsMutex)
        {
            _mutex.ReleaseMutex();
        }
        _mutex.Dispose();
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
