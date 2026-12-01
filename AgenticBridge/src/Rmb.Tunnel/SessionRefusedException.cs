namespace Rmb.Tunnel;

/// <summary>The peer refused a secure session attempt, for example because its owner paused sharing (M3bF-C1 §4.1).</summary>
public sealed class SessionRefusedException(string reason) : IOException($"The peer refused the secure session: {reason}.")
{
    public string Reason { get; } = reason;
}