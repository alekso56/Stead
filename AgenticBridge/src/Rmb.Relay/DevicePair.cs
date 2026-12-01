namespace Rmb.Relay;

internal readonly record struct DevicePair(string First, string Second)
{
    public static DevicePair Between(string deviceId, string peerId) =>
        string.CompareOrdinal(deviceId, peerId) <= 0 ? new(deviceId, peerId) : new(peerId, deviceId);
}
