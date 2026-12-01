using Rmb.RelayClient;
using RelayLink = Rmb.RelayClient.RelayClient;

namespace Rmb.Bridge.App;

internal static class BridgeSetup
{
    internal static void Create(string directory, Uri relayUrl, string deviceName)
    {
        RelayLink.ValidateSettings(relayUrl, deviceName);
        using var identity = DeviceIdentity.LoadOrCreate(directory);
        DeviceStorage.Write(BridgeSettings.PathIn(directory), new BridgeSettings(relayUrl, deviceName), overwrite: false);
    }
}
