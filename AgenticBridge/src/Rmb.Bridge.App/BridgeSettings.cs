using Rmb.RelayClient;

namespace Rmb.Bridge.App;

internal sealed record BridgeSettings(Uri RelayUrl, string DeviceName)
{
    public static string PathIn(string directory) => Path.Combine(directory, "settings.json");
}

internal sealed record PairedTarget(string Alias, RelayPeer Peer)
{
    public static string PathIn(string directory) => Path.Combine(directory, "targets.json");
}

