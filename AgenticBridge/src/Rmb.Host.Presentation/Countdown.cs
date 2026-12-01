using System.Globalization;

namespace Rmb.Host.Presentation;

internal sealed class Countdown : IDisposable
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(1);
    private readonly Func<TimeSpan> _remaining;
    private readonly Action _tick;
    private readonly object _gate = new();
    private ITimer? _timer;

    internal Countdown(TimeProvider clock, Func<TimeSpan> remaining, Action tick)
    {
        _remaining = remaining;
        _tick = tick;
        _timer = clock.CreateTimer(_ => Tick(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    internal static string Format(TimeSpan remaining)
    {
        var seconds = (long)Math.Ceiling(Math.Max(0, remaining.TotalSeconds));
        return string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}:{seconds % 60:00}");
    }

    internal void Start() => Tick();

    public void Dispose()
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
        }
    }

    private void Tick()
    {
        if (ScheduleNextTick())
        {
            _tick();
        }
    }

    private bool ScheduleNextTick()
    {
        lock (_gate)
        {
            if (_timer is null)
            {
                return false;
            }

            var remaining = _remaining();
            if (remaining <= TimeSpan.Zero)
            {
                _timer.Dispose();
                _timer = null;
            }
            else
            {
                _timer.Change(remaining < TickInterval ? remaining : TickInterval, Timeout.InfiniteTimeSpan);
            }

            return true;
        }
    }
}
