using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Rmb.RelayClient;

namespace Rmb.Bridge.Connect;

public enum AiApp
{
    ClaudeDesktop,
    ClaudeCode,
    ChatGpt,
}

public enum AppState
{
    NotFound,
    NotConnected,
    Connected,
}

public sealed record ConnectResult(bool Changed, string? BackupPath, string Message);

/// <summary>Connects the Bridge to AI apps and backs up their configuration before editing it.</summary>
public sealed class AppConnector(UserFolders folders, string shimPath, string dataDirectory, string? claudeCli, TimeProvider clock)
{
    internal const string ServerName = "rmb";
    internal const string DataDirectoryOption = "--data-dir";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private bool _cliAddedWithoutConfig;

    public AppState GetState(AiApp app)
    {
        var path = GetConfigPath(app);
        if (path is null)
        {
            return AppState.NotFound;
        }

        try
        {
            var original = ReadConfig(path);
            if (original is null)
            {
                return AppState.NotConnected;
            }

            var connected = app == AiApp.ChatGpt
                ? new ChatGptConfig(original, shimPath).PointsToShim
                : PointsToShim(GetMcpServers(ReadJsonObject(original))?[ServerName]);
            return connected ? AppState.Connected : AppState.NotConnected;
        }
        catch (Exception exception) when (exception is JsonException or DecoderFallbackException)
        {
            // AppState has no unreadable case. Connect and Disconnect return the read error.
            return AppState.NotConnected;
        }
    }

    public ConnectResult Connect(AiApp app) => Change(app, connect: true);

    public ConnectResult Disconnect(AiApp app) => Change(app, connect: false);

    private ConnectResult Change(AiApp app, bool connect)
    {
        string? backupPath = null;
        try
        {
            var path = GetConfigPath(app);
            if (path is null)
            {
                return Unchanged("App was not found.");
            }

            var fullPath = Path.GetFullPath(path);
            var mutexPath = OperatingSystem.IsWindows() ? fullPath.ToUpperInvariant() : fullPath;
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(mutexPath)));
            using var configLock = new Mutex(initiallyOwned: false, "Rmb.AppConnector." + hash);
            try
            {
                configLock.WaitOne();
            }
            catch (AbandonedMutexException)
            {
                // The mutex is now owned by this thread. Read the current configuration from disk.
            }

            try
            {
                return ChangeConfig(app, fullPath, connect, ref backupPath);
            }
            finally
            {
                configLock.ReleaseMutex();
            }
        }
        catch (Exception exception) when (exception is JsonException or DecoderFallbackException)
        {
            return Unchanged("Could not read the app configuration.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return new ConnectResult(false, backupPath, $"Could not update the app configuration: {exception.Message}");
        }
    }

    private ConnectResult ChangeConfig(AiApp app, string path, bool connect, ref string? backupPath)
    {
        var original = ReadConfig(path);
        byte[] updated;
        if (app == AiApp.ChatGpt)
        {
            var config = new ChatGptConfig(original ?? [], shimPath);
            if (config.HasEntry && !config.OwnsBlock)
            {
                return Unchanged("The app already has an rmb entry that the Bridge cannot change.");
            }

            if (connect == config.OwnsBlock)
            {
                return AlreadyInState(connect);
            }

            updated = connect ? config.AddBlock(dataDirectory) : config.RemoveBlock();
        }
        else
        {
            var root = original is null ? new JsonObject() : ReadJsonObject(original);
            var servers = GetMcpServers(root);
            var connected = PointsToShim(servers?[ServerName]);
            if (!connected && servers?.ContainsKey(ServerName) == true)
            {
                return Unchanged("The app already has an rmb entry pointing elsewhere.");
            }

            if (app == AiApp.ClaudeCode && claudeCli is not null)
            {
                if (original is not null)
                {
                    _cliAddedWithoutConfig = false;
                }

                connected |= original is null && _cliAddedWithoutConfig;
                if (connect == connected)
                {
                    return AlreadyInState(connect);
                }

                backupPath = BackupConfig(path, original);
                var error = ClaudeCommand.Run(claudeCli, folders, connect, shimPath, dataDirectory);
                if (error is not null)
                {
                    return new ConnectResult(false, backupPath, error);
                }

                // A CLI launcher can manage its own configuration. Remember its successful add
                // for undo in this instance when there is no user file to inspect.
                _cliAddedWithoutConfig = connect && original is null && !File.Exists(path);
                return Changed(connect, backupPath);
            }

            if (connect == connected)
            {
                return AlreadyInState(connect);
            }

            if (connect)
            {
                if (servers is null)
                {
                    servers = new JsonObject();
                    root["mcpServers"] = servers;
                }

                var entry = new JsonObject();
                if (app == AiApp.ClaudeCode)
                {
                    entry["type"] = "stdio";
                }

                entry["command"] = shimPath;
                entry["args"] = new JsonArray(DataDirectoryOption, dataDirectory);
                servers.Add(ServerName, entry);
            }
            else
            {
                servers!.Remove(ServerName);
            }

            updated = JsonSerializer.SerializeToUtf8Bytes(root, JsonOptions);
        }

        backupPath = BackupConfig(path, original);
        if (!ConfigFile.TryWrite(path, updated, overwrite: original is not null))
        {
            throw new IOException("The configuration was created while it was being updated. Try again.");
        }

        return Changed(connect, backupPath);
    }

    private string? GetConfigPath(AiApp app)
    {
        switch (app)
        {
            case AiApp.ClaudeDesktop:
                var desktop = FindClaudeDesktopFolder();
                return desktop is null ? null : Path.Combine(desktop, "claude_desktop_config.json");
            case AiApp.ClaudeCode:
                var claudeJson = Path.Combine(folders.UserProfile, ".claude.json");
                return claudeCli is not null || File.Exists(claudeJson) ? claudeJson : null;
            case AiApp.ChatGpt:
                var codex = Path.Combine(folders.UserProfile, ".codex");
                return Directory.Exists(codex) ? Path.Combine(codex, "config.toml") : null;
            default:
                throw new ArgumentOutOfRangeException(nameof(app));
        }
    }

    private string? FindClaudeDesktopFolder()
    {
        const string PackagePrefix = "Claude_";
        var dataPath = Path.Combine(folders.LocalAppData, "Claude-Data");
        var roaming = Path.Combine(folders.AppData, "Claude");
        var hasDataFolders = Directory.Exists(dataPath);
        var hasRoamingFolder = Directory.Exists(roaming);
        if (!hasDataFolders && hasRoamingFolder)
        {
            return roaming;
        }

        var packagesPath = Path.Combine(folders.LocalAppData, "Packages");
        var packages = Directory.Exists(packagesPath)
            ? Directory.EnumerateDirectories(packagesPath)
                .Where(package => Path.GetFileName(package).StartsWith(PackagePrefix, StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.OrdinalIgnoreCase).ToArray()
            : [];
        if (packages.Length > 0 && hasDataFolders)
        {
            var dataFolders = Directory.GetDirectories(dataPath);
            foreach (var package in packages)
            {
                var name = Path.GetFileName(package);
                var dataFolder = name.Length > PackagePrefix.Length
                    ? Array.Find(dataFolders, folder => string.Equals(Path.GetFileName(folder), name, StringComparison.OrdinalIgnoreCase))
                    : null;
                if (dataFolder is not null)
                {
                    return dataFolder;
                }
            }
        }

        return hasRoamingFolder
            ? roaming
            : packages.Select(package => Path.Combine(package, "LocalCache", "Roaming", "Claude"))
                .FirstOrDefault(Directory.Exists);
    }

    private string? BackupConfig(string path, byte[]? original)
    {
        var current = ReadConfig(path);
        if ((original is null) != (current is null) ||
            (original is not null && !original.AsSpan().SequenceEqual(current)))
        {
            throw new IOException("The configuration changed while it was being read. Try again.");
        }

        if (original is null)
        {
            return null;
        }

        var stamp = clock.GetLocalNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var baseBackupPath = $"{path}.rmb-backup-{stamp}";
        var backupPath = baseBackupPath;
        for (var suffix = 2; ; suffix++)
        {
            if (ConfigFile.TryWrite(backupPath, original, overwrite: false))
            {
                return backupPath;
            }

            backupPath = string.Create(CultureInfo.InvariantCulture, $"{baseBackupPath}-{suffix}");
        }
    }

    private static byte[]? ReadConfig(string path)
    {
        try
        {
            return File.ReadAllBytes(path);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static JsonObject ReadJsonObject(byte[] content)
    {
        var json = content.AsSpan();
        if (json.StartsWith(Encoding.UTF8.Preamble))
        {
            json = json[Encoding.UTF8.Preamble.Length..];
        }

        return JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject
            ?? throw new JsonException("The configuration must be a JSON object.");
    }

    private static JsonObject? GetMcpServers(JsonObject root)
    {
        if (!root.TryGetPropertyValue("mcpServers", out var servers))
        {
            return null;
        }

        return servers as JsonObject ?? throw new JsonException("mcpServers must be a JSON object.");
    }

    private bool PointsToShim(JsonNode? entry) =>
        entry is JsonObject server && server["command"] is JsonValue command &&
        command.TryGetValue<string>(out var path) && ConfigFile.SameCommand(shimPath, path);

    private static ConnectResult AlreadyInState(bool connect) =>
        Unchanged(connect ? "Already connected." : "Already disconnected.");

    private static ConnectResult Changed(bool connect, string? backupPath) =>
        new(true, backupPath, connect ? "Connected." : "Disconnected.");

    private static ConnectResult Unchanged(string message) => new(false, null, message);
}
