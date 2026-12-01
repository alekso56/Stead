using System.Text.Json.Nodes;
using Microsoft.Extensions.Time.Testing;
using Rmb.Bridge.Connect;
using Rmb.RelayClient;

namespace Rmb.Bridge.Tests;

/// <summary>R10: one-click connection to the AI apps, with backups and undo. Contract M3a-C1 §4.1.</summary>
public sealed class AppConnectorTests : IDisposable
{
    private const string Shim = @"C:\Program Files\RMB\rmb-mcp.exe";
    private const string Data = @"C:\Users\Anna\AppData\Local\RMB";
    private const string Backup = ".rmb-backup-20261125-120000";

    private readonly string _profile = Directory.CreateTempSubdirectory("rmb-connect-").FullName;
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));

    public AppConnectorTests() => _clock.SetLocalTimeZone(TimeZoneInfo.Utc);

    private string DesktopConfig => Path.Combine(_profile, @"AppData\Roaming\Claude\claude_desktop_config.json");

    private string ClaudeJson => Path.Combine(_profile, ".claude.json");

    private string CodexToml => Path.Combine(_profile, @".codex\config.toml");

    [Fact]
    public void T_R10_01_claude_desktop_connect_adds_only_our_entry_and_makes_a_backup()
    {
        var original = """{"mcpServers": {"other": {"command": "o.exe"}}, "theme": "dark"}""";
        Write(DesktopConfig, original);
        var connector = Connector();

        Assert.Equal(AppState.NotConnected, connector.GetState(AiApp.ClaudeDesktop));
        var result = connector.Connect(AiApp.ClaudeDesktop);

        Assert.True(result.Changed, result.Message);
        Assert.Equal(DesktopConfig + Backup, result.BackupPath);
        Assert.Equal(original, File.ReadAllText(result.BackupPath!));
        var json = JsonNode.Parse(File.ReadAllText(DesktopConfig))!;
        Assert.Equal(Shim, json["mcpServers"]!["rmb"]!["command"]!.GetValue<string>());
        Assert.Equal(["--data-dir", Data], json["mcpServers"]!["rmb"]!["args"]!.AsArray().Select(item => item!.GetValue<string>()));
        Assert.Equal("o.exe", json["mcpServers"]!["other"]!["command"]!.GetValue<string>());
        Assert.Equal("dark", json["theme"]!.GetValue<string>());
        Assert.Equal(AppState.Connected, connector.GetState(AiApp.ClaudeDesktop));

        var again = connector.Connect(AiApp.ClaudeDesktop);
        Assert.False(again.Changed);
        Assert.Null(again.BackupPath);
    }

    [Fact]
    public void T_R10_02_claude_desktop_undo_removes_only_our_entry()
    {
        Write(DesktopConfig, """{"mcpServers": {"other": {"command": "o.exe"}}, "theme": "dark"}""");
        var connector = Connector();
        connector.Connect(AiApp.ClaudeDesktop);
        _clock.Advance(TimeSpan.FromSeconds(1));

        var result = connector.Disconnect(AiApp.ClaudeDesktop);

        Assert.True(result.Changed, result.Message);
        Assert.Equal(DesktopConfig + ".rmb-backup-20261125-120001", result.BackupPath);
        var json = JsonNode.Parse(File.ReadAllText(DesktopConfig))!;
        Assert.Null(json["mcpServers"]!["rmb"]);
        Assert.Equal("o.exe", json["mcpServers"]!["other"]!["command"]!.GetValue<string>());
        Assert.Equal("dark", json["theme"]!.GetValue<string>());
        Assert.Equal(AppState.NotConnected, connector.GetState(AiApp.ClaudeDesktop));
        Assert.False(connector.Disconnect(AiApp.ClaudeDesktop).Changed);
    }

    [Fact]
    public void T_R10_03_an_app_that_is_not_installed_is_reported_and_left_alone()
    {
        var connector = Connector();

        Assert.Equal(AppState.NotFound, connector.GetState(AiApp.ClaudeDesktop));
        Assert.Equal(AppState.NotFound, connector.GetState(AiApp.ClaudeCode));
        Assert.Equal(AppState.NotFound, connector.GetState(AiApp.ChatGpt));
        Assert.False(connector.Connect(AiApp.ChatGpt).Changed);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_profile));
    }

    [Fact]
    public void T_R10_04_claude_code_without_the_cli_edits_its_user_file()
    {
        Write(ClaudeJson, """{"numStartups": 3, "projects": {"D:\\p": {"mcpServers": {"x": {"command": "x.exe"}}}}}""");
        var connector = Connector();

        var connected = connector.Connect(AiApp.ClaudeCode);
        var json = JsonNode.Parse(File.ReadAllText(ClaudeJson))!;

        Assert.True(connected.Changed, connected.Message);
        Assert.Equal("stdio", json["mcpServers"]!["rmb"]!["type"]!.GetValue<string>());
        Assert.Equal(Shim, json["mcpServers"]!["rmb"]!["command"]!.GetValue<string>());
        Assert.Equal(3, json["numStartups"]!.GetValue<int>());
        Assert.NotNull(json["projects"]!["D:\\p"]!["mcpServers"]!["x"]);
        Assert.Equal(AppState.Connected, connector.GetState(AiApp.ClaudeCode));

        connector.Disconnect(AiApp.ClaudeCode);
        Assert.Null(JsonNode.Parse(File.ReadAllText(ClaudeJson))!["mcpServers"]?["rmb"]);
    }

    [Fact]
    public void T_R10_05_claude_code_with_the_cli_uses_claude_mcp_add_and_remove()
    {
        var log = Path.Combine(_profile, "cli-args.txt");
        var cli = Path.Combine(_profile, "fake-claude.cmd");
        File.WriteAllText(cli, $"@echo off\r\necho %*>>\"{log}\"\r\nexit /b 0\r\n");
        var connector = new AppConnector(UserFolders.UnderProfile(_profile), Shim, Data, cli, _clock);

        Assert.True(connector.Connect(AiApp.ClaudeCode).Changed);
        connector.Disconnect(AiApp.ClaudeCode);

        var lines = File.ReadAllLines(log).Select(line => line.Trim()).ToArray();
        Assert.Equal($"mcp add --scope user rmb -- {Shim} --data-dir {Data}", lines[0].Replace("\"", string.Empty));
        Assert.Equal("mcp remove --scope user rmb", Assert.Single(lines, line => line.StartsWith("mcp remove", StringComparison.Ordinal)));
    }

    [Fact]
    public void T_R10_06_chatgpt_connect_appends_a_marked_block_and_undo_restores_the_exact_file()
    {
        var original = "# my settings\nmodel = \"gpt\"\n\n[mcp_servers.unityMCP]\ncommand = 'uvx.exe'\n";
        Write(CodexToml, original);
        var connector = Connector();

        var connected = connector.Connect(AiApp.ChatGpt);
        var text = File.ReadAllText(CodexToml);

        Assert.True(connected.Changed, connected.Message);
        Assert.Equal(original, File.ReadAllText(connected.BackupPath!));
        Assert.StartsWith(original.TrimEnd('\n'), text);
        Assert.Contains("# rmb: added by Remote MCP Bridge\n[mcp_servers.rmb]\n", text.Replace("\r\n", "\n"));
        Assert.Contains($"command = '{Shim}'", text);
        Assert.Contains($"args = ['--data-dir', '{Data}']", text);
        Assert.Equal(AppState.Connected, connector.GetState(AiApp.ChatGpt));

        _clock.Advance(TimeSpan.FromSeconds(1));
        var undone = connector.Disconnect(AiApp.ChatGpt);

        Assert.True(undone.Changed, undone.Message);
        Assert.Equal(original, File.ReadAllText(CodexToml));
    }

    [Fact]
    public void T_R10_07_an_existing_rmb_entry_that_is_not_ours_is_never_overwritten()
    {
        var toml = "[mcp_servers.rmb]\ncommand = 'someone-elses.exe'\n";
        Write(CodexToml, toml);
        Write(DesktopConfig, """{"mcpServers": {"rmb": {"command": "D:\\other\\thing.exe"}}}""");
        var connector = Connector();

        var chatgpt = connector.Connect(AiApp.ChatGpt);
        var desktop = connector.Connect(AiApp.ClaudeDesktop);

        Assert.False(chatgpt.Changed);
        Assert.False(desktop.Changed);
        Assert.Equal(toml, File.ReadAllText(CodexToml));
        Assert.Contains("thing.exe", File.ReadAllText(DesktopConfig));
        Assert.Empty(Directory.EnumerateFiles(_profile, "*.rmb-backup-*", SearchOption.AllDirectories));
    }

    [Fact]
    public void T_R10_08_a_malformed_config_file_is_not_changed()
    {
        Write(DesktopConfig, "{ broken");
        var connector = Connector();

        var result = connector.Connect(AiApp.ClaudeDesktop);

        Assert.False(result.Changed);
        Assert.Equal("{ broken", File.ReadAllText(DesktopConfig));
    }

    [Fact]
    public void T_R10_09_the_store_variant_of_claude_desktop_is_used_when_it_is_the_only_one()
    {
        var store = Path.Combine(_profile, @"AppData\Local\Packages\Claude_pzs8sxrjxfjjc\LocalCache\Roaming\Claude");
        Directory.CreateDirectory(store);
        var connector = Connector();

        var result = connector.Connect(AiApp.ClaudeDesktop);

        Assert.True(result.Changed, result.Message);
        Assert.Null(result.BackupPath);
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(store, "claude_desktop_config.json")))!;
        Assert.Equal(Shim, json["mcpServers"]!["rmb"]!["command"]!.GetValue<string>());
        Assert.False(File.Exists(DesktopConfig));
    }

    [Fact]
    public void T_R10_11_backups_made_in_the_same_second_never_overwrite_each_other()
    {
        // Regression (change request from M3a-T4, contract M3a-C3): connect and undo in one second reused one backup name.
        const string Original = """{"theme": "dark"}""";
        Write(DesktopConfig, Original);
        var connector = Connector();

        var connected = connector.Connect(AiApp.ClaudeDesktop);
        var undone = connector.Disconnect(AiApp.ClaudeDesktop);

        Assert.NotNull(connected.BackupPath);
        Assert.NotNull(undone.BackupPath);
        Assert.NotEqual(connected.BackupPath, undone.BackupPath);
        Assert.Equal(Original, File.ReadAllText(connected.BackupPath!));
        Assert.Contains("rmb", File.ReadAllText(undone.BackupPath!));
        Assert.StartsWith(DesktopConfig + Backup, undone.BackupPath);
    }

    public void Dispose() => Directory.Delete(_profile, recursive: true);

    private AppConnector Connector() => new(UserFolders.UnderProfile(_profile), Shim, Data, claudeCli: null, _clock);

    private static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}
