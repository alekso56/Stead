using System.Diagnostics;
using Rmb.RelayClient;

namespace Rmb.Bridge.Connect;

internal static class ClaudeCommand
{
    public static string? Run(string executable, UserFolders folders, bool connect, string shimPath, string dataDirectory)
    {
        var extension = Path.GetExtension(executable);
        var isBatch = OperatingSystem.IsWindows() &&
            (extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase) || extension.Equals(".bat", StringComparison.OrdinalIgnoreCase));
        var start = new ProcessStartInfo(isBatch ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment["USERPROFILE"] = folders.UserProfile;
        start.Environment["HOME"] = folders.UserProfile;
        start.Environment["APPDATA"] = folders.AppData;
        start.Environment["LOCALAPPDATA"] = folders.LocalAppData;
        start.Environment.Remove("CLAUDE_CONFIG_DIR");

        if (isBatch)
        {
            // cmd.exe expands these quoted values once. The command line itself contains only
            // fixed syntax, so spaces, percent signs and shell operators in paths stay data.
            foreach (var argument in new[] { "/d", "/v:off", "/c", "%RMB_CLAUDE_SCRIPT%" })
            {
                start.ArgumentList.Add(argument);
            }

            start.Environment["RMB_CLAUDE_SCRIPT"] = QuoteBatchPath(executable);
        }

        foreach (var argument in new[] { "mcp", connect ? "add" : "remove", "--scope", "user", AppConnector.ServerName })
        {
            start.ArgumentList.Add(argument);
        }

        if (connect)
        {
            start.ArgumentList.Add("--");
            AddPath("RMB_CLAUDE_SHIM", shimPath);
            start.ArgumentList.Add(AppConnector.DataDirectoryOption);
            AddPath("RMB_CLAUDE_DATA_DIR", dataDirectory);
        }

        using var process = Process.Start(start);
        if (process is null)
        {
            return "Could not start the Claude CLI.";
        }

        var output = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
        var error = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        if (!process.WaitForExit(30_000))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            return "The Claude CLI timed out.";
        }

        Task.WhenAll(output, error).GetAwaiter().GetResult();
        return process.ExitCode == 0 ? null : $"The Claude CLI exited with code {process.ExitCode}.";

        void AddPath(string variable, string path)
        {
            if (isBatch)
            {
                start.Environment[variable] = QuoteBatchPath(path);
                start.ArgumentList.Add($"%{variable}%");
            }
            else
            {
                start.ArgumentList.Add(path);
            }
        }
    }

    private static string QuoteBatchPath(string path)
    {
        if (path.AsSpan().ContainsAny('"', '\r', '\n'))
        {
            throw new IOException("The Claude CLI cannot accept a path containing a double quote or line break.");
        }

        return $"\"{path}\"";
    }
}
