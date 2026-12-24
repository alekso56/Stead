using Rmb.RelayClient;

namespace Rmb.Bridge.App;

internal sealed record BridgeSettings(Uri RelayUrl, string DeviceName)
{
    public bool ChatWithOwners { get; init; } = true;

    /// <summary>The transfer folder the user chose; null: the default one.</summary>
    public string? ImageFolder { get; init; }

    public static string PathIn(string directory) => Path.Combine(directory, "settings.json");

    /// <summary>settings.json read as <typeparamref name="T"/>; null when there is none yet.</summary>
    public static T? ReadIfPresent<T>(string directory) where T : class
    {
        try
        {
            return DeviceStorage.Read<T>(PathIn(directory));
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }
}

internal sealed record PairedTarget(string Alias, RelayPeer Peer)
{
    public static string PathIn(string directory) => Path.Combine(directory, "targets.json");
}

