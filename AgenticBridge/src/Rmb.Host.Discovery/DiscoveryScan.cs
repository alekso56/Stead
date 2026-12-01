using System.Text;
using System.Text.Json;
using Rmb.Host.Servers;
using Rmb.RelayClient;
using Tomlyn;
using Tomlyn.Model;

namespace Rmb.Host.Discovery;

internal sealed class DiscoveryScan
{
    private const string ClaudeDesktop = "Claude Desktop";
    private const string ClaudeCode = "Claude Code";
    private const string ClaudeCodeProject = "Claude Code project";
    private const string ClaudeDesktopFile = "claude_desktop_config.json";
    private const string McpServers = "mcpServers";
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public List<(string Source, ConfiguredServer Server)> Entries { get; } = [];

    public List<DiscoveryProblem> Problems { get; } = [];

    public void Read(UserFolders folders)
    {
        ReadJsonFile(Path.Combine(folders.AppData, "Claude", ClaudeDesktopFile), ClaudeDesktop);
        ReadClaudeStorePackages(Path.Combine(folders.LocalAppData, "Packages"));
        ReadClaudeData(Path.Combine(folders.LocalAppData, "Claude-Data"));
        ReadClaudeCode(folders.UserProfile);
        ReadCodex(Path.Combine(folders.UserProfile, ".codex", "config.toml"));
        ReadJsonFile(Path.Combine(folders.AppData, "Code", "User", "mcp.json"), "VS Code", "servers",
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        ReadJsonFile(Path.Combine(folders.UserProfile, ".cursor", "mcp.json"), "Cursor");
    }

    private void ReadClaudeData(string directory)
    {
        string[] folders;
        try
        {
            folders = Directory.GetDirectories(directory);
        }
        catch (DirectoryNotFoundException)
        {
            return;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Problems.Add(new DiscoveryProblem(directory, "could not list Claude Desktop data folders"));
            return;
        }

        foreach (var folder in folders.Order(StringComparer.Ordinal))
        {
            ReadJsonFile(Path.Combine(folder, ClaudeDesktopFile), ClaudeDesktop);
        }
    }

    private void ReadClaudeStorePackages(string packagesDirectory)
    {
        string[] packages;
        try
        {
            packages = Directory.GetDirectories(packagesDirectory, "Claude_*");
        }
        catch (DirectoryNotFoundException)
        {
            return;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Problems.Add(new DiscoveryProblem(packagesDirectory, "could not list Claude Desktop packages"));
            return;
        }

        foreach (var package in packages.Order(StringComparer.Ordinal))
        {
            ReadJsonFile(Path.Combine(package, "LocalCache", "Roaming", "Claude", ClaudeDesktopFile), ClaudeDesktop);
        }
    }

    private void ReadClaudeCode(string profile)
    {
        var file = Path.Combine(profile, ".claude.json");
        using var document = ReadJsonDocument(file);
        if (document is null)
        {
            return;
        }

        ReadJsonServers(document.RootElement, McpServers, file, ClaudeCode);
        if (!TryGetJsonObject(document.RootElement, "projects", file, out var projects))
        {
            return;
        }

        var projectFiles = new List<string>();
        foreach (var project in projects.EnumerateObject())
        {
            if (project.Value.ValueKind == JsonValueKind.Object)
            {
                ReadJsonServers(project.Value, McpServers, file, ClaudeCode);
            }
            else
            {
                Problems.Add(new DiscoveryProblem(file, "expected a Claude Code project object"));
            }

            try
            {
                var projectPath = Path.GetFullPath(project.Name, Path.GetFullPath(profile));
                projectFiles.Add(Path.Combine(projectPath, ".mcp.json"));
            }
            catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException
                or InvalidOperationException)
            {
                Problems.Add(new DiscoveryProblem(file, "invalid Claude Code project path"));
            }
        }

        foreach (var projectFile in projectFiles.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ReadJsonFile(projectFile, ClaudeCodeProject);
        }
    }

    private void ReadJsonFile(string file, string source, string property = McpServers, JsonDocumentOptions options = default)
    {
        using var document = ReadJsonDocument(file, options);
        if (document is not null)
        {
            ReadJsonServers(document.RootElement, property, file, source);
        }
    }

    private JsonDocument? ReadJsonDocument(string file, JsonDocumentOptions options = default)
    {
        if (ReadFile(file) is not { } content)
        {
            return null;
        }

        try
        {
            var document = JsonDocument.Parse(content, options);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                return document;
            }

            document.Dispose();
            Problems.Add(new DiscoveryProblem(file, "expected a JSON object"));
        }
        catch (JsonException)
        {
            Problems.Add(new DiscoveryProblem(file, "invalid JSON"));
        }

        return null;
    }

    private bool TryGetJsonObject(JsonElement parent, string property, string file, out JsonElement value)
    {
        if (!parent.TryGetProperty(property, out value))
        {
            return false;
        }

        if (value.ValueKind == JsonValueKind.Object)
        {
            return true;
        }

        Problems.Add(new DiscoveryProblem(file, $"expected an object for {property}"));
        return false;
    }

    private void ReadJsonServers(JsonElement parent, string property, string file, string source)
    {
        if (!TryGetJsonObject(parent, property, file, out var servers))
        {
            return;
        }

        foreach (var entry in servers.EnumerateObject())
        {
            try
            {
                if (ReadJsonServer(entry) is { } server)
                {
                    Entries.Add((source, server));
                }
            }
            catch (Exception exception) when (exception is JsonException or FormatException or InvalidOperationException)
            {
                Problems.Add(new DiscoveryProblem(file, "invalid MCP server entry"));
            }
        }
    }

    private static ConfiguredServer? ReadJsonServer(JsonProperty entry)
    {
        var value = entry.Value;
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException();
        }

        if (ReadJsonProperty<string>(value, "command") is { } command)
        {
            return IsBridgeCommand(command) ? null : CreateStdioServer(entry.Name, command,
                ReadJsonProperty<string[]>(value, "args"), ReadJsonProperty<Dictionary<string, string>>(value, "env"),
                ReadJsonProperty<string>(value, "cwd"));
        }

        return CreateHttpServer(entry.Name, ReadJsonProperty<string>(value, "url"),
            ReadJsonProperty<Dictionary<string, string>>(value, "headers"));
    }

    private static T? ReadJsonProperty<T>(JsonElement entry, string name) where T : class =>
        entry.TryGetProperty(name, out var value) ? value.Deserialize<T>() ?? throw new FormatException() : null;

    private void ReadCodex(string file)
    {
        if (ReadFile(file) is not { } content)
        {
            return;
        }

        TomlTable? root;
        try
        {
            root = TomlSerializer.Deserialize<TomlTable>(content);
        }
        catch (TomlException)
        {
            Problems.Add(new DiscoveryProblem(file, "invalid TOML"));
            return;
        }

        if (root is null || !root.TryGetValue("mcp_servers", out var value))
        {
            return;
        }

        if (value is not TomlTable servers)
        {
            Problems.Add(new DiscoveryProblem(file, "expected a table for mcp_servers"));
            return;
        }

        foreach (var (name, entry) in servers)
        {
            try
            {
                if (ReadTomlServer(name, entry) is { } server)
                {
                    Entries.Add(("Codex", server));
                }
            }
            catch (FormatException)
            {
                Problems.Add(new DiscoveryProblem(file, "invalid MCP server entry"));
            }
        }
    }

    private static ConfiguredServer? ReadTomlServer(string name, object? entry)
    {
        if (entry is not TomlTable table)
        {
            throw new FormatException();
        }

        if (ReadTomlProperty<string>(table, "command") is { } command)
        {
            if (IsBridgeCommand(command))
            {
                return null;
            }

            var args = ReadTomlProperty<TomlArray>(table, "args")?
                .Select(value => value as string ?? throw new FormatException()).ToArray();
            var env = ReadTomlProperty<TomlTable>(table, "env")?
                .ToDictionary(pair => pair.Key, pair => pair.Value as string ?? throw new FormatException(), StringComparer.Ordinal);
            return CreateStdioServer(name, command, args, env, ReadTomlProperty<string>(table, "cwd"));
        }

        return CreateHttpServer(name, ReadTomlProperty<string>(table, "url"), headers: null);
    }

    private static T? ReadTomlProperty<T>(TomlTable entry, string name) where T : class =>
        entry.TryGetValue(name, out var value) ? value as T ?? throw new FormatException() : null;

    private static bool IsBridgeCommand(string command)
    {
        // Recognize Windows paths even when scanning a profile from a different platform.
        var fileName = Path.GetFileName(command.Trim().Trim('"').Replace('\\', '/'));
        return string.Equals(fileName, "rmb-mcp.exe", StringComparison.OrdinalIgnoreCase)
            || string.Equals(fileName, "Rmb.Bridge.exe", StringComparison.OrdinalIgnoreCase);
    }

    private static ConfiguredServer CreateStdioServer(string name, string command, string[]? args,
        Dictionary<string, string>? env, string? workingDirectory)
    {
        if (string.IsNullOrWhiteSpace(command) || args?.Any(value => value is null) == true
            || env?.Values.Any(value => value is null) == true)
        {
            throw new FormatException();
        }

        return new ConfiguredServer(name, "stdio", Command: command, Args: args, Env: env, WorkingDirectory: workingDirectory);
    }

    private static ConfiguredServer CreateHttpServer(string name, string? url, Dictionary<string, string>? headers)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var endpoint) || endpoint.Scheme is not ("http" or "https")
            || endpoint.Host.Length == 0 || headers?.Values.Any(value => value is null) == true)
        {
            throw new FormatException();
        }

        return new ConfiguredServer(name, "http", Url: url, Headers: headers);
    }

    private string? ReadFile(string file)
    {
        try
        {
            return File.ReadAllText(file, Utf8);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            Problems.Add(new DiscoveryProblem(file, "could not read configuration file"));
            return null;
        }
    }
}
