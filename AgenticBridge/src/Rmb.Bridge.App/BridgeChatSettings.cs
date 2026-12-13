using System.Text.Json.Nodes;
using Rmb.RelayClient;

namespace Rmb.Bridge.App;

/// <summary>The Bridge's "Chat with PC owners" setting in settings.json (contract M3j-C1 §7.1).</summary>
public static class BridgeChatSettings
{
    private const string PropertyName = "chatWithOwners";

    public static bool Read(string dataDirectory) => ReadIfPresent<BridgeSettings>(dataDirectory)?.ChatWithOwners ?? true;

    public static void Write(string dataDirectory, bool on)
    {
        Directory.CreateDirectory(dataDirectory);
        var settings = ReadIfPresent<JsonObject>(dataDirectory) ?? new JsonObject();
        settings[PropertyName] = on;
        DeviceStorage.Write(BridgeSettings.PathIn(dataDirectory), settings);
    }

    private static T? ReadIfPresent<T>(string dataDirectory) where T : class
    {
        try
        {
            return DeviceStorage.Read<T>(BridgeSettings.PathIn(dataDirectory));
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }
}
