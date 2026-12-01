using System.Text.Json.Nodes;
using Microsoft.Extensions.Time.Testing;
using Rmb.Bridge.Connect;
using Rmb.RelayClient;

namespace Rmb.Bridge.Tests;

/// <summary>DEV-005: Connect uses the config file the installed Claude Desktop reads. Contract M3bF-C1 §1.</summary>
public sealed class AppConnectorClaudeDataTests : IDisposable
{
    private const string Shim = @"C:\Program Files\RMB\rmb-mcp.exe";
    private const string Data = @"C:\Users\Anna\AppData\Local\RMB";

    private readonly string _profile = Directory.CreateTempSubdirectory("rmb-claude-data-").FullName;
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));

    public AppConnectorClaudeDataTests() => _clock.SetLocalTimeZone(TimeZoneInfo.Utc);

    private string Package => Path.Combine(_profile, @"AppData\Local\Packages\Claude_pzs8sxrjxfjjc");

    private string ClaudeDataConfig => Path.Combine(_profile, @"AppData\Local\Claude-Data\claude_pzs8sxrjxfjjc\claude_desktop_config.json");

    private string RoamingConfig => Path.Combine(_profile, @"AppData\Roaming\Claude\claude_desktop_config.json");

    private string RedirectedConfig => Path.Combine(Package, @"LocalCache\Roaming\Claude\claude_desktop_config.json");

    [Fact]
    public void T_R10_12_the_claude_data_folder_of_the_installed_package_wins_over_older_locations()
    {
        Directory.CreateDirectory(Package);
        const string Live = """{"mcpServers": {"unityMCP": {"command": "uvx.exe"}}, "preferences": {"sidebarMode": "epitaxy"}}""";
        Write(ClaudeDataConfig, Live);
        Write(RoamingConfig, """{"mcpServers": {"old": {"command": "old.exe"}}}""");
        Write(RedirectedConfig, """{"mcpServers": {"older": {"command": "older.exe"}}}""");
        var connector = Connector();

        Assert.Equal(AppState.NotConnected, connector.GetState(AiApp.ClaudeDesktop));
        var result = connector.Connect(AiApp.ClaudeDesktop);

        Assert.True(result.Changed, result.Message);
        Assert.StartsWith(ClaudeDataConfig + ".rmb-backup-", result.BackupPath);
        Assert.Equal(Live, File.ReadAllText(result.BackupPath!));
        var json = JsonNode.Parse(File.ReadAllText(ClaudeDataConfig))!;
        Assert.Equal(Shim, json["mcpServers"]!["rmb"]!["command"]!.GetValue<string>());
        Assert.Equal("uvx.exe", json["mcpServers"]!["unityMCP"]!["command"]!.GetValue<string>());
        Assert.Equal("epitaxy", json["preferences"]!["sidebarMode"]!.GetValue<string>());
        Assert.Equal("""{"mcpServers": {"old": {"command": "old.exe"}}}""", File.ReadAllText(RoamingConfig));
        Assert.Equal("""{"mcpServers": {"older": {"command": "older.exe"}}}""", File.ReadAllText(RedirectedConfig));
        Assert.Equal(AppState.Connected, connector.GetState(AiApp.ClaudeDesktop));

        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(connector.Disconnect(AiApp.ClaudeDesktop).Changed);
        Assert.Null(JsonNode.Parse(File.ReadAllText(ClaudeDataConfig))!["mcpServers"]!["rmb"]);
        Assert.Equal(AppState.NotConnected, connector.GetState(AiApp.ClaudeDesktop));
    }

    [Fact]
    public void T_R10_13_a_claude_data_folder_without_its_package_is_ignored()
    {
        Write(ClaudeDataConfig, """{"mcpServers": {}}""");
        Write(RoamingConfig, """{"mcpServers": {}}""");
        var connector = Connector();

        Assert.True(connector.Connect(AiApp.ClaudeDesktop).Changed);

        Assert.NotNull(JsonNode.Parse(File.ReadAllText(RoamingConfig))!["mcpServers"]!["rmb"]);
        Assert.Equal("""{"mcpServers": {}}""", File.ReadAllText(ClaudeDataConfig));
    }

    [Fact]
    public void T_R10_14_the_package_suffix_is_matched_ignoring_case_and_a_missing_config_is_created()
    {
        Directory.CreateDirectory(Path.Combine(_profile, @"AppData\Local\Packages\Claude_AbC123"));
        var folder = Path.Combine(_profile, @"AppData\Local\Claude-Data\claude_abc123");
        Directory.CreateDirectory(folder);
        Write(RoamingConfig, """{"mcpServers": {}}""");
        var connector = Connector();

        var result = connector.Connect(AiApp.ClaudeDesktop);

        Assert.True(result.Changed, result.Message);
        Assert.Null(result.BackupPath);
        var config = Path.Combine(folder, "claude_desktop_config.json");
        Assert.Equal(Shim, JsonNode.Parse(File.ReadAllText(config))!["mcpServers"]!["rmb"]!["command"]!.GetValue<string>());
        Assert.Equal("""{"mcpServers": {}}""", File.ReadAllText(RoamingConfig));
    }

    public void Dispose() => Directory.Delete(_profile, recursive: true);

    private AppConnector Connector() => new(UserFolders.UnderProfile(_profile), Shim, Data, claudeCli: null, _clock);

    private static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}
