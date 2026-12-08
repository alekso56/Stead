using System.IO;
using System.Text.Json;
using Rmb.Host.Presentation;
using Rmb.RelayClient;

namespace Rmb.Host.App;

/// <summary>ui-state.json: the tray notice flag and the orb's place (contract M3k-C1 §3).</summary>
public sealed class UiStateFile(string directory)
{
    private static readonly object SaveLock = new();
    private readonly string _path = Path.Combine(directory, "ui-state.json");

    public bool TrayNoticeShown => ReadTrayNotice(Read());

    public OrbPlace? Orb => ReadOrb(Read());

    public void SaveTrayNoticeShown()
    {
        lock (SaveLock)
        {
            Write(trayNoticeShown: true, ReadOrb(Read()));
        }
    }

    public void SaveOrb(OrbPlace place)
    {
        lock (SaveLock)
        {
            Write(ReadTrayNotice(Read()), place);
        }
    }

    private JsonElement Read()
    {
        try
        {
            return DeviceStorage.Read<JsonElement>(_path);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            return default;
        }
    }

    private void Write(bool trayNoticeShown, OrbPlace? place)
    {
        var orb = place is null ? null : new SavedOrb(place.Edge.ToString().ToLowerInvariant(), place.X, place.Y);
        Directory.CreateDirectory(directory);
        DeviceStorage.Write(_path, new SavedState(trayNoticeShown, orb));
    }

    private static bool ReadTrayNotice(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object &&
        root.TryGetProperty("trayNoticeShown", out var shown) && shown.ValueKind == JsonValueKind.True;

    private static OrbPlace? ReadOrb(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("orb", out var orb) || orb.ValueKind != JsonValueKind.Object ||
            !orb.TryGetProperty("edge", out var edgeName) || edgeName.ValueKind != JsonValueKind.String ||
            !TryReadCoordinate(orb, "x", out var x) || !TryReadCoordinate(orb, "y", out var y))
        {
            return null;
        }

        return edgeName.GetString()?.ToLowerInvariant() switch
        {
            "right" => new OrbPlace(OrbEdge.Right, x, y),
            "left" => new OrbPlace(OrbEdge.Left, x, y),
            "top" => new OrbPlace(OrbEdge.Top, x, y),
            _ => null,
        };
    }

    private static bool TryReadCoordinate(JsonElement orb, string name, out double coordinate)
    {
        coordinate = 0;
        return orb.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
            value.TryGetDouble(out coordinate) && double.IsFinite(coordinate);
    }

    private sealed record SavedOrb(string Edge, double X, double Y);

    private sealed record SavedState(bool TrayNoticeShown, SavedOrb? Orb);
}
