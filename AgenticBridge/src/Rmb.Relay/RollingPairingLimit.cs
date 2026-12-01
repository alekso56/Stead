using System.Globalization;

namespace Rmb.Relay;

internal sealed class RollingPairingLimit(TimeProvider clock, int limit)
{
    private static readonly TimeSpan Window = TimeSpan.FromHours(1);

    private readonly Queue<(string Key, long Timestamp)> _attempts = new();
    private readonly Dictionary<string, int> _counts = [];

    // The connection lock serializes access to each limit.
    public bool TryCount(string key)
    {
        var now = clock.GetTimestamp();
        while (_attempts.TryPeek(out var attempt) && clock.GetElapsedTime(attempt.Timestamp, now) >= Window)
        {
            _attempts.Dequeue();
            var remaining = _counts[attempt.Key] - 1;
            if (remaining == 0)
            {
                _counts.Remove(attempt.Key);
            }
            else
            {
                _counts[attempt.Key] = remaining;
            }
        }

        var count = _counts.GetValueOrDefault(key);
        if (count >= limit)
        {
            return false;
        }

        _counts[key] = count + 1;
        _attempts.Enqueue((key, now));
        return true;
    }

    public static int ReadLimit(IConfiguration configuration, string name, int defaultLimit)
    {
        if (configuration[name] is not { } configured)
        {
            return defaultLimit;
        }

        if (!int.TryParse(configured, NumberStyles.Integer, CultureInfo.InvariantCulture, out var limit) || limit < 0)
        {
            throw new InvalidOperationException($"{name} must be a non-negative integer.");
        }

        return limit;
    }
}
