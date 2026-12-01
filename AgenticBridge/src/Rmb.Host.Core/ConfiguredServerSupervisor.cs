using Rmb.Host.Control;
using Rmb.Host.Servers;

namespace Rmb.Host;

internal sealed class ConfiguredServerSupervisor : IDisposable
{
    private readonly ServerSupervisor _supervisor = new();
    private readonly AsyncLocal<StreamStop?> _streamStop = new();
    private readonly Action<string> _write;

    public ConfiguredServerSupervisor(Action<string> write)
    {
        _write = write;
        _supervisor.ServerStopped += OnServerStopped;
    }

    public async Task<RunningServer> StartAsync(ConfiguredServer server, GatewayLink link,
        TaskCompletionSource streamStop, Action<string?> availabilityChanged, CancellationToken cancellationToken)
    {
        // The supervisor starts its per-process observer in StartAsync. Its execution context
        // carries this stream's signal to ServerStopped, whose arguments identify only the name.
        // Several peers can have separate instances of the same configured server.
        var state = new StreamStop(streamStop, availabilityChanged);
        _streamStop.Value = state;
        var running = await _supervisor.StartAsync(server, link.InnerClientOptions, cancellationToken);
        state.Started();
        return running;
    }

    private void OnServerStopped(string name, string reason)
    {
        _write($"SERVER STOPPED {name} {reason}");
        _streamStop.Value?.Stopped(reason);
    }

    public void Dispose() => _supervisor.Dispose();

    private sealed class StreamStop(TaskCompletionSource signal, Action<string?> availabilityChanged)
    {
        private readonly Lock _gate = new();

        public void Started()
        {
            lock (_gate)
            {
                if (!signal.Task.IsCompleted)
                {
                    availabilityChanged(null);
                }
            }
        }

        public void Stopped(string reason)
        {
            lock (_gate)
            {
                try
                {
                    availabilityChanged(reason);
                }
                finally
                {
                    signal.TrySetResult();
                }
            }
        }
    }
}
