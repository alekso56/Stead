using System.Globalization;
using Rmb.RelayClient;

namespace Rmb.Bridge.Connect;

/// <summary>Removes what the Bridge created outside its install folder.</summary>
public static class BridgeUninstall
{
    public static UninstallReport CleanUp(string dataDirectory, UserFolders folders, string? claudeCli, TimeProvider clock)
    {
        var problems = new List<string>();
        var shimPath = Path.Combine(folders.LocalAppData, "RemoteMcpBridge", "current", "rmb-mcp.exe");
        var claudeCode = Path.Combine(folders.UserProfile, ".claude.json");
        var chatGpt = Path.Combine(folders.UserProfile, ".codex", "config.toml");
        string[] claudeDesktop = [];
        Attempt("Find Claude Desktop configurations", () =>
            claudeDesktop = UninstallAppConfigs.ClaudeDesktopPaths(folders, problems));

        var connector = new AppConnector(folders, shimPath, dataDirectory, claudeCli, clock);
        foreach (var app in Enum.GetValues<AiApp>())
        {
            Attempt($"Disconnect {app}", () => Disconnect(app));
        }

        foreach (var config in claudeDesktop.Append(claudeCode).Append(chatGpt))
        {
            Attempt($"Find backups of {config}", () => DeleteBackups(config));
        }

        Attempt("Delete the Bridge device key", () => DeviceIdentity.Delete(dataDirectory));
        Attempt("Clean the Bridge data folder", DeleteData);
        return new UninstallReport(problems.ToArray());

        void Disconnect(AiApp app)
        {
            var result = connector.Disconnect(app);
            if (result.Message is "The app already has an rmb entry pointing elsewhere." or
                "The app already has an rmb entry that the Bridge cannot change.")
            {
                // A previous installation may have written a different launcher path into this config.
                var config = app switch
                {
                    AiApp.ClaudeDesktop => claudeDesktop.FirstOrDefault(path => Directory.Exists(Path.GetDirectoryName(path))),
                    AiApp.ClaudeCode => claudeCode,
                    AiApp.ChatGpt => chatGpt,
                    _ => throw new ArgumentOutOfRangeException(nameof(app)),
                };
                if (config is not null && UninstallAppConfigs.FindPreviousShim(app, config, dataDirectory) is { } previousShim &&
                    !ConfigFile.SameCommand(shimPath, previousShim))
                {
                    result = new AppConnector(folders, previousShim, dataDirectory, claudeCli, clock).Disconnect(app);
                }
            }

            if (!result.Changed && result.Message is not ("App was not found." or "Already disconnected."))
            {
                problems.Add($"Disconnect {app}: {result.Message}");
            }
        }

        void DeleteBackups(string config)
        {
            var prefix = Path.GetFileName(config) + ".rmb-backup-";
            string[] backups;
            try
            {
                backups = Directory.GetFiles(Path.GetDirectoryName(config)!, prefix + "*");
            }
            catch (DirectoryNotFoundException)
            {
                return;
            }

            foreach (var backup in backups)
            {
                var name = Path.GetFileName(backup);
                if (name.StartsWith(prefix, StringComparison.Ordinal) && IsBackupStamp(name.AsSpan(prefix.Length)))
                {
                    Attempt($"Delete backup {backup}", () => File.Delete(backup));
                }
            }
        }

        void DeleteData()
        {
            string[] entries;
            try
            {
                if ((File.GetAttributes(dataDirectory) & FileAttributes.ReparsePoint) != 0)
                {
                    Directory.Delete(dataDirectory);
                    return;
                }

                entries = Directory.GetFileSystemEntries(dataDirectory);
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                return;
            }

            foreach (var entry in entries)
            {
                Attempt($"Delete Bridge data entry {entry}", () => DeleteDataEntry(entry));
            }

            try
            {
                if (!Directory.EnumerateFileSystemEntries(dataDirectory).Any())
                {
                    Directory.Delete(dataDirectory);
                }
            }
            catch (DirectoryNotFoundException)
            {
                // The data folder is already gone.
            }
        }

        void Attempt(string step, Action action)
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                // Each cleanup step must run even when an earlier step fails.
                problems.Add($"{step}: {exception.Message}");
            }
        }
    }

    private static bool IsBackupStamp(ReadOnlySpan<char> stamp)
    {
        const string format = "yyyyMMdd-HHmmss";
        if (stamp.Length < format.Length ||
            !DateTime.TryParseExact(stamp[..format.Length], format, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            return false;
        }

        return stamp.Length == format.Length ||
            (stamp.Length > format.Length + 1 && stamp[format.Length] == '-' && stamp[format.Length + 1] != '0' &&
             int.TryParse(stamp[(format.Length + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var suffix) && suffix >= 2);
    }

    private static void DeleteDataEntry(string entry)
    {
        try
        {
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.Directory) == 0)
            {
                File.Delete(entry);
            }
            else if (!Path.GetFileName(entry).Equals("host", StringComparison.OrdinalIgnoreCase))
            {
                Directory.Delete(entry, recursive: true);
            }
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            // The entry is already gone.
        }
    }
}
