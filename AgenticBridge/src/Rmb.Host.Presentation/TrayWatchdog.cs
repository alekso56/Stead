namespace Rmb.Host.Presentation;

public enum TrayAction
{
    None,
    Reregister,
    PauseSharing,
}

public sealed class TrayWatchdog(TimeProvider clock, TimeSpan grace)
{
    private long? _missingSince;
    private bool _pauseRequested;

    public TrayAction Check(bool registered)
    {
        if (registered)
        {
            _missingSince = null;
            _pauseRequested = false;
            return TrayAction.None;
        }

        _missingSince ??= clock.GetTimestamp();
        if (!_pauseRequested && clock.GetElapsedTime(_missingSince.Value) >= grace)
        {
            _pauseRequested = true;
            return TrayAction.PauseSharing;
        }

        return TrayAction.Reregister;
    }
}
