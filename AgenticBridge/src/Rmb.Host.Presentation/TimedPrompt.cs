namespace Rmb.Host.Presentation;

internal sealed class TimedPrompt<T>
{
    private readonly TimeProvider _clock;
    private readonly long _started;
    private readonly TimeSpan _timeout;
    private readonly T _denied;
    private readonly Countdown _countdown;
    private readonly object _gate = new();
    private readonly TaskCompletionSource<T> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TimeSpan? _remainingAtAnswer;

    internal TimedPrompt(TimeProvider clock, TimeSpan timeout, T denied)
    {
        _clock = clock;
        _started = clock.GetTimestamp();
        _timeout = timeout;
        _denied = denied;
        _countdown = new Countdown(clock, RemainingNow, OnTick);
    }

    internal event Action? Changed;

    internal Task<T> Result => _result.Task;

    internal bool CanAnswer => !Result.IsCompleted && RemainingNow() > TimeSpan.Zero;

    internal string DeniesInText
    {
        get
        {
            lock (_gate)
            {
                return $"Denies by itself in {Countdown.Format(_remainingAtAnswer ?? RemainingNow())}";
            }
        }
    }

    internal void Start() => _countdown.Start();

    internal void Answer(T answer)
    {
        lock (_gate)
        {
            if (Result.IsCompleted)
            {
                return;
            }

            var remaining = RemainingNow();
            _remainingAtAnswer = remaining;
            _result.SetResult(remaining > TimeSpan.Zero ? answer : _denied);
        }

        _countdown.Dispose();
        Changed?.Invoke();
    }

    private TimeSpan RemainingNow() => _timeout - _clock.GetElapsedTime(_started);

    private void OnTick()
    {
        if (RemainingNow() <= TimeSpan.Zero)
        {
            Answer(_denied);
        }
        else if (!Result.IsCompleted)
        {
            Changed?.Invoke();
        }
    }
}
