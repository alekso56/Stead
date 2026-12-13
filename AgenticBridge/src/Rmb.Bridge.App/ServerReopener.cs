namespace Rmb.Bridge.App;

/// <summary>Decides when the Bridge tries again to open a shared server that isn't connected, during one secure session (DEV-020, S19).</summary>
public sealed class ServerReopener : IAsyncDisposable
{
    public static readonly TimeSpan FirstDelay = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan MaximumDelay = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan ListingInterval = TimeSpan.FromSeconds(30);

    private readonly TimeProvider _time;
    private readonly Func<string, CancellationToken, Task<bool>> _open;
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<string, WaitingServer> _waiting = new(StringComparer.Ordinal);
    private bool _disposed;

    /// <param name="time">The clock and timers.</param>
    /// <param name="open">Opens the named server once. True when it is connected; false or an exception when it isn't.</param>
    public ServerReopener(TimeProvider time, Func<string, CancellationToken, Task<bool>> open)
    {
        _time = time;
        _open = open;
    }

    /// <summary>The server isn't connected: its first open failed or its connection ended.</summary>
    public void Dropped(string server)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (_waiting.TryGetValue(server, out var waiting))
            {
                if (waiting.Running is not null)
                {
                    waiting.DroppedDuringTry = true;
                }

                return;
            }

            waiting = new WaitingServer(server) { LastStart = _time.GetTimestamp() };
            _waiting.Add(server, waiting);
            ScheduleTimedTry(waiting);
        }
    }

    /// <summary>An AI app asked for the tool list.</summary>
    public void ToolsListed()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            var now = _time.GetTimestamp();
            foreach (var waiting in _waiting.Values)
            {
                if (waiting.Running is null && _time.GetElapsedTime(waiting.LastStart, now) >= ListingInterval)
                {
                    StartTry(waiting, timed: false);
                }
            }
        }
    }

    /// <summary>Stops every try; waits for a running try to end.</summary>
    public async ValueTask DisposeAsync()
    {
        var running = new List<Task>();
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (var waiting in _waiting.Values)
            {
                waiting.Timer?.Dispose();
                if (waiting.Running is { } task)
                {
                    running.Add(task);
                }
            }

            _waiting.Clear();
        }

        try
        {
            await _stop.CancelAsync().ConfigureAwait(false);
        }
        finally
        {
            try
            {
                await Task.WhenAll(running).ConfigureAwait(false);
            }
            finally
            {
                _stop.Dispose();
            }
        }
    }

    private void ScheduleTimedTry(WaitingServer waiting)
    {
        ITimer? timer = null;
        timer = _time.CreateTimer(_ =>
        {
            lock (_gate)
            {
                // A superseded timer may already have queued its callback.
                if (!_disposed && waiting.Timer == timer)
                {
                    StartTry(waiting, timed: true);
                }
            }
        }, null, waiting.Delay, Timeout.InfiniteTimeSpan);
        waiting.Timer = timer;
    }

    private void StartTry(WaitingServer waiting, bool timed)
    {
        waiting.Timer?.Dispose();
        waiting.Timer = null;
        waiting.Running = Task.Run(() => TryOpenAsync(waiting, timed));
    }

    private async Task TryOpenAsync(WaitingServer waiting, bool timed)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            waiting.LastStart = _time.GetTimestamp();
        }

        bool opened;
        try
        {
            opened = await _open(waiting.Name, _stop.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // A failed open follows the same schedule whether it throws or returns false.
            opened = false;
        }

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            waiting.Running = null;
            if (waiting.DroppedDuringTry)
            {
                waiting.DroppedDuringTry = false;
                waiting.Delay = FirstDelay;
                waiting.LastStart = _time.GetTimestamp();
            }
            else if (opened)
            {
                _waiting.Remove(waiting.Name);
                return;
            }
            else if (timed)
            {
                waiting.Delay = TimeSpan.FromTicks(Math.Min(waiting.Delay.Ticks * 2, MaximumDelay.Ticks));
            }

            ScheduleTimedTry(waiting);
        }
    }

    private sealed class WaitingServer(string name)
    {
        public string Name { get; } = name;
        public TimeSpan Delay { get; set; } = FirstDelay;
        public long LastStart { get; set; }
        public ITimer? Timer { get; set; }
        public Task? Running { get; set; }
        public bool DroppedDuringTry { get; set; }
    }
}
