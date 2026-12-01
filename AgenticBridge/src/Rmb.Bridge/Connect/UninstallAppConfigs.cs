using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Rmb.RelayClient;

namespace Rmb.Bridge.Connect;

internal static partial class UninstallAppConfigs
{
    private const string ClaudeDesktopConfig = "claude_desktop_config.json";
    private const string ClaudePackagePrefix = "Claude_";
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static string[] ClaudeDesktopPaths(UserFolders folders, List<string> problems)
    {
        // Preserve AppConnector's precedence for the current config, and include older locations for backups.
        var packages = ReadDirectories(Path.Combine(folders.LocalAppData, "Packages"))
            .Where(path => Path.GetFileName(path).StartsWith(ClaudePackagePrefix, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var dataFolders = packages.Length == 0 ? [] : ReadDirectories(Path.Combine(folders.LocalAppData, "Claude-Data"));
        var configs = new List<string>();
        foreach (var package in packages)
        {
            var name = Path.GetFileName(package);
            if (name.Length > ClaudePackagePrefix.Length &&
                Array.Find(dataFolders, path => string.Equals(Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase)) is { } dataFolder)
            {
                configs.Add(Path.Combine(dataFolder, ClaudeDesktopConfig));
            }
        }

        configs.Add(Path.Combine(folders.AppData, "Claude", ClaudeDesktopConfig));
        configs.AddRange(packages.Select(package => Path.Combine(package, "LocalCache", "Roaming", "Claude", ClaudeDesktopConfig)));
        return configs.ToArray();

        string[] ReadDirectories(string path)
        {
            try
            {
                return Directory.GetDirectories(path);
            }
            catch (DirectoryNotFoundException)
            {
                return [];
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                problems.Add($"Find Claude Desktop configurations in {path}: {exception.Message}");
                return [];
            }
        }
    }

    public static string? FindPreviousShim(AiApp app, string path, string dataDirectory)
    {
        byte[] content;
        try
        {
            content = File.ReadAllBytes(path);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        var start = content.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
        return app == AiApp.ChatGpt ? FindTomlShim(content, start, dataDirectory) : FindJsonShim(content.AsMemory(start), dataDirectory);
    }

    private static string? FindJsonShim(ReadOnlyMemory<byte> content, string dataDirectory)
    {
        using var config = JsonDocument.Parse(content, new JsonDocumentOptions { AllowDuplicateProperties = false });
        if (config.RootElement.TryGetProperty("mcpServers", out var servers) &&
            servers.TryGetProperty(AppConnector.ServerName, out var entry) && entry.ValueKind == JsonValueKind.Object &&
            entry.TryGetProperty("command", out var command) && command.ValueKind == JsonValueKind.String &&
            entry.TryGetProperty("args", out var args) && args.ValueKind == JsonValueKind.Array && args.GetArrayLength() == 2 &&
            args[0].ValueKind == JsonValueKind.String && args[0].GetString() == AppConnector.DataDirectoryOption &&
            args[1].ValueKind == JsonValueKind.String && IsBridgeShim(command.GetString()!, args[1].GetString()!, dataDirectory))
        {
            return command.GetString();
        }

        return null;
    }

    private static string? FindTomlShim(byte[] content, int start, string dataDirectory)
    {
        // Only consider launcher candidates inside the complete block that AppConnector recognizes.
        var text = Utf8.GetString(content.AsSpan(start));
        foreach (Match match in BridgeTomlBlock().Matches(text))
        {
            var command = match.Groups["command"].Value;
            if (IsBridgeShim(command, match.Groups["data"].Value, dataDirectory) && new ChatGptConfig(content, command).OwnsBlock)
            {
                return command;
            }
        }

        return null;
    }

    private static bool IsBridgeShim(string command, string configuredDataDirectory, string dataDirectory) =>
        ConfigFile.SameCommand("rmb-mcp.exe", Path.GetFileName(command)) && ConfigFile.SameCommand(dataDirectory, configuredDataDirectory);

    [GeneratedRegex("""
        ^# rmb: added by Remote MCP Bridge\r?\n\[mcp_servers\.rmb\]\r?\ncommand = (?<commandQuote>'''|')(?<command>[^\r\n]+?)\k<commandQuote>\r?\nargs = \['--data-dir', (?<dataQuote>'''|')(?<data>[^\r\n]+?)\k<dataQuote>\]\r?$
        """, RegexOptions.Multiline)]
    private static partial Regex BridgeTomlBlock();
}
