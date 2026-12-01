using System.Diagnostics;
using System.Globalization;

namespace Rmb.Install;

/// <summary>Removes Velopack's logs for one product after uninstall (M3cF-C2 §4).</summary>
public static class VelopackLogCleanup
{
    public sealed record CleanupPlan(IReadOnlyList<string> Files, bool RemoveFolder);

    public static CleanupPlan Plan(string velopackFolder, string packId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packId);

        const string logPrefix = "velopack_";
        const string logExtension = ".log";
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        var productPrefix = $"{logPrefix}{packId}.";
        var files = new List<string>();
        var sharedLogs = new List<string>();
        var hasOtherProductLogs = false;
        try
        {
            foreach (var path in Directory.EnumerateFiles(Path.GetFullPath(velopackFolder)))
            {
                var name = Path.GetFileName(path);
                if (name.Equals("velopack.log", comparison))
                {
                    sharedLogs.Add(path);
                }
                else if (name.StartsWith(logPrefix, comparison) && name.EndsWith(logExtension, comparison))
                {
                    if (name.StartsWith(productPrefix, comparison))
                    {
                        files.Add(path);
                    }
                    else
                    {
                        hasOtherProductLogs = true;
                    }
                }
            }
        }
        catch (DirectoryNotFoundException)
        {
            return new CleanupPlan([], RemoveFolder: false);
        }

        var removeFolder = sharedLogs.Count > 0 && !hasOtherProductLogs;
        if (removeFolder)
        {
            files.AddRange(sharedLogs);
        }
        return new CleanupPlan(files.AsReadOnly(), removeFolder);
    }

    public static void ScheduleAfterExit(CleanupPlan plan, string velopackFolder, TimeSpan delay)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(delay, TimeSpan.FromSeconds(int.MaxValue - 1));
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(velopackFolder));
        if (folder.StartsWith(@"\\.\", StringComparison.Ordinal) || folder.IndexOfAny(['?', '*', '"']) >= 0 || folder.Any(char.IsControl))
        {
            throw new ArgumentException("The Velopack folder must be an ordinary directory path.", nameof(velopackFolder));
        }

        RefuseReparsePoint(folder);
        var systemDirectory = Environment.SystemDirectory;
        var startInfo = new ProcessStartInfo(Path.Combine(systemDirectory, "cmd.exe"))
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WorkingDirectory = systemDirectory,
        };
        startInfo.Environment["RMB_CLEANUP_PING"] = Path.Combine(systemDirectory, "ping.exe");
        startInfo.Environment["RMB_CLEANUP_FOLDER"] = folder;
        var invalidFileNameChars = Path.GetInvalidFileNameChars();
        for (var index = 0; index < plan.Files.Count; index++)
        {
            var file = Path.GetFullPath(plan.Files[index]);
            var relativePath = Path.GetRelativePath(folder, file);
            var parts = relativePath.Split(Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(relativePath) || parts.Any(part =>
                part is "" or "." or ".." || part.IndexOfAny(invalidFileNameChars) >= 0))
            {
                throw new ArgumentException("Each planned log must be a file inside the Velopack folder.", nameof(plan));
            }

            var directory = folder;
            foreach (var part in parts.AsSpan(0, parts.Length - 1))
            {
                directory = Path.Combine(directory, part);
                RefuseReparsePoint(directory);
            }
            startInfo.Environment[FormattableString.Invariant($"RMB_CLEANUP_FILE_{index + 1}")] = Path.Combine(directory, parts[^1]);
        }

        // Ping sends its first request immediately and spaces subsequent requests one second apart.
        var pingCount = ((int)Math.Ceiling(delay.TotalSeconds) + 1).ToString(CultureInfo.InvariantCulture);
        var command = $"\"!RMB_CLEANUP_PING!\" -n {pingCount} 127.0.0.1 >nul || exit /b 1";
        if (plan.Files.Count > 0)
        {
            // Delayed expansion keeps file names out of cmd's command parsing, even with % or ! in the path.
            var fileCount = plan.Files.Count.ToString(CultureInfo.InvariantCulture);
            command += $" & for /l %I in (1,1,{fileCount}) do @if exist \"!RMB_CLEANUP_FILE_%I!\" "
                + "if not exist \"!RMB_CLEANUP_FILE_%I!\\\" del /f /q /a \"!RMB_CLEANUP_FILE_%I!\"";
        }
        if (!plan.RemoveFolder)
        {
            // Check after deleting the planned logs, since another uninstall may have run during the delay.
            // Group the loop so cmd continues to shared-log cleanup when the wildcard finds no files.
            command += " & (for %L in (\"!RMB_CLEANUP_FOLDER!\\velopack_*.log\") do @exit /b)";
        }
        command += " & if exist \"!RMB_CLEANUP_FOLDER!\\velopack.log\" "
            + "if not exist \"!RMB_CLEANUP_FOLDER!\\velopack.log\\\" del /f /q /a \"!RMB_CLEANUP_FOLDER!\\velopack.log\""
            + " & if exist \"!RMB_CLEANUP_FOLDER!\\\" rmdir \"!RMB_CLEANUP_FOLDER!\"";
        startInfo.Arguments = $"/d /v:on /s /c \"{command}\"";

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start Velopack log cleanup.");
    }

    private static void RefuseReparsePoint(string directory)
    {
        try
        {
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
            {
                throw new ArgumentException("Velopack log cleanup cannot run through a linked folder.");
            }
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            // The folder may already be gone by the time the cleanup is scheduled.
        }
    }
}
