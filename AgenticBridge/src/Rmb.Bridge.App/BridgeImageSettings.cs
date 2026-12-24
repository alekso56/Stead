using System.Text.Json.Nodes;
using Rmb.RelayClient;

namespace Rmb.Bridge.App;

/// <summary>The transfer folder in settings.json (M3n-C1 §6.5).</summary>
public static class BridgeImageSettings
{
    private const string PropertyName = "imageFolder";

    public static string Read(string dataDirectory)
    {
        if (BridgeSettings.ReadIfPresent<BridgeSettings>(dataDirectory)?.ImageFolder is { } folder && !string.IsNullOrWhiteSpace(folder))
        {
            return folder;
        }

        var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        return pictures.Length == 0
            ? Path.Combine(Path.GetFullPath(dataDirectory), "images")
            : Path.Combine(pictures, "Remote help");
    }

    public static void Write(string dataDirectory, string folder)
    {
        Directory.CreateDirectory(dataDirectory);
        var settings = BridgeSettings.ReadIfPresent<JsonObject>(dataDirectory) ?? new JsonObject();
        settings[PropertyName] = folder;
        DeviceStorage.Write(BridgeSettings.PathIn(dataDirectory), settings);
    }

    /// <summary>Why this folder can't be the transfer folder; null when it can.</summary>
    public static string? Check(string folder)
    {
        const string notLocal = "Choose a folder on this PC with a full path, such as D:\\Pictures.";
        // Network and device paths start with two separators, so only drive letters pass.
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder) || folder.Length < 3 || folder[1] != ':'
            || folder.AsSpan(2).Contains(':') || folder.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || folder.IndexOfAny(['*', '?']) >= 0)
        {
            return notLocal;
        }

        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var root = Path.GetPathRoot(full)!;
        if (new DriveInfo(root).DriveType == DriveType.Network)
        {
            return notLocal;
        }

        if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
        {
            return "Choose a folder of its own, not a whole drive.";
        }

        if (IsSame(full, Environment.SpecialFolder.UserProfile))
        {
            return "Choose a folder inside your user folder, not the user folder itself.";
        }

        if (IsSameOrBelow(full, Environment.SpecialFolder.Windows))
        {
            return "Choose a folder outside the Windows folder.";
        }

        return IsSameOrBelow(full, Environment.SpecialFolder.ProgramFiles) || IsSameOrBelow(full, Environment.SpecialFolder.ProgramFilesX86)
            ? "Choose a folder outside Program Files."
            : null;
    }

    private static bool IsSame(string full, Environment.SpecialFolder special)
    {
        var path = Environment.GetFolderPath(special);
        return path.Length > 0 && string.Equals(full, Path.TrimEndingDirectorySeparator(path), StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSameOrBelow(string full, Environment.SpecialFolder special)
    {
        var path = Environment.GetFolderPath(special);
        return IsSame(full, special)
            || (path.Length > 0 && full.StartsWith(Path.TrimEndingDirectorySeparator(path) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase));
    }
}
