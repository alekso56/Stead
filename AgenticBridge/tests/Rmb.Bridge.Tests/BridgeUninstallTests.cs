using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Time.Testing;
using Rmb.Bridge.Connect;
using Rmb.RelayClient;

namespace Rmb.Bridge.Tests;

/// <summary>D1: uninstall removes the Bridge's entries in AI apps, its backups, its key and its data. Contract M3c-C1 §3.2.</summary>
[SupportedOSPlatform("windows")]
public sealed class BridgeUninstallTests : IDisposable
{
    private readonly string _profile = Directory.CreateTempSubdirectory("rmb-bridge-uninstall-").FullName;
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));

    public BridgeUninstallTests() => _clock.SetLocalTimeZone(TimeZoneInfo.Utc);

    private UserFolders Folders => UserFolders.UnderProfile(_profile);

    private string Data => Path.Combine(Folders.LocalAppData, "RMB");

    private string DesktopConfig => Path.Combine(_profile, @"AppData\Roaming\Claude\claude_desktop_config.json");

    private string CodexToml => Path.Combine(_profile, @".codex\config.toml");

    [Fact]
    public void T_D1_03_entries_backups_key_and_data_go_and_the_host_folder_stays()
    {
        Write(DesktopConfig, """{"mcpServers": {"other": {"command": "o.exe"}}, "theme": "dark"}""");
        Write(CodexToml, "model = \"gpt\"\n\n[mcp_servers.other]\ncommand = \"o.exe\"\n");
        var connector = new AppConnector(Folders, @"C:\Users\Anna\AppData\Local\RemoteMcpBridge\current\rmb-mcp.exe", Data, null, _clock);
        Assert.True(connector.Connect(AiApp.ClaudeDesktop).Changed);
        Assert.True(connector.Connect(AiApp.ChatGpt).Changed);
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(connector.Disconnect(AiApp.ClaudeDesktop).Changed);
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(connector.Connect(AiApp.ClaudeDesktop).Changed);
        Assert.NotEmpty(Backups());

        Write(Path.Combine(Data, "settings.json"), "{}");
        Write(Path.Combine(Data, "targets.json"), "[]");
        Write(Path.Combine(Data, "http.json"), "{}");
        Write(Path.Combine(Data, "logs", "bridge.log"), "x");
        Write(Path.Combine(Data, "host", "settings.json"), "{}");
        DeviceIdentity.LoadOrCreate(Data).Dispose();

        var report = BridgeUninstall.CleanUp(Data, Folders, null, _clock);

        Assert.Empty(report.Problems);
        var desktop = JsonNode.Parse(File.ReadAllText(DesktopConfig))!;
        Assert.Null(desktop["mcpServers"]!["rmb"]);
        Assert.Equal("o.exe", desktop["mcpServers"]!["other"]!["command"]!.GetValue<string>());
        Assert.Equal("dark", desktop["theme"]!.GetValue<string>());
        var codex = File.ReadAllText(CodexToml);
        Assert.DoesNotContain("rmb", codex, StringComparison.Ordinal);
        Assert.Contains("[mcp_servers.other]", codex, StringComparison.Ordinal);
        Assert.Empty(Backups());
        Assert.False(CngKey.Exists(DeviceIdentity.KeyNameFor(Data), CngProvider.MicrosoftSoftwareKeyStorageProvider));
        Assert.Equal([Path.Combine(Data, "host")], Directory.GetFileSystemEntries(Data));
        Assert.True(File.Exists(Path.Combine(Data, "host", "settings.json")));
    }

    [Fact]
    public void T_D1_04_files_that_are_not_ours_stay_and_an_empty_data_folder_goes()
    {
        Write(DesktopConfig, """{"mcpServers": {"other": {"command": "o.exe"}}}""");
        var mine = DesktopConfig + ".bak";
        var elsewhere = Path.Combine(_profile, "Documents", "notes.txt.rmb-backup-20261125-120000");
        Write(mine, "user's own backup");
        Write(elsewhere, "not next to an app config");
        Write(Path.Combine(Data, "settings.json"), "{}");

        var report = BridgeUninstall.CleanUp(Data, Folders, null, _clock);

        Assert.Empty(report.Problems);
        Assert.True(File.Exists(mine));
        Assert.True(File.Exists(elsewhere));
        Assert.Equal("""{"mcpServers": {"other": {"command": "o.exe"}}}""", File.ReadAllText(DesktopConfig));
        Assert.False(Directory.Exists(Data));
        Assert.Empty(BridgeUninstall.CleanUp(Data, Folders, null, _clock).Problems);
    }

    public void Dispose()
    {
        DeviceIdentity.Delete(Data);
        Directory.Delete(_profile, recursive: true);
    }

    private string[] Backups() =>
        Directory.GetFiles(_profile, "*.rmb-backup-*", SearchOption.AllDirectories)
            .Where(path => !path.Contains(Path.Combine(_profile, "Documents"), StringComparison.OrdinalIgnoreCase))
            .ToArray();

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
