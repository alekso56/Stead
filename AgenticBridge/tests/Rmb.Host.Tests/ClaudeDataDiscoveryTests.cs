using System.Text.Json;
using Rmb.Host.Discovery;
using Rmb.RelayClient;

namespace Rmb.Host.Tests;

/// <summary>DEV-009: discovery reads the file the packaged Claude Desktop uses. Contract M3f-C1 §1.</summary>
public sealed class ClaudeDataDiscoveryTests : IDisposable
{
    private readonly string _profile = Directory.CreateTempSubdirectory("rmb-claude-data-").FullName;

    private UserFolders Folders => UserFolders.UnderProfile(_profile);

    [Fact]
    public void T_DEV9_01_a_server_only_in_the_claude_data_file_is_found_as_claude_desktop()
    {
        Write(@"AppData\Local\Claude-Data\claude_pzs8sxrjxfjjc\claude_desktop_config.json",
            new { mcpServers = new Dictionary<string, object> { ["unityMCP"] = new { command = @"C:\Tools\uvx.exe", args = new[] { "mcp-for-unity" } } } });

        var result = ServerDiscovery.Scan(Folders);

        var unity = Assert.Single(result.Servers);
        Assert.Equal("unitymcp", unity.Name);
        Assert.Equal(["Claude Desktop"], unity.Sources);
        Assert.Equal(@"C:\Tools\uvx.exe", unity.Server.Command);
        Assert.Empty(result.Problems);
    }

    [Fact]
    public void T_DEV9_02_the_same_server_in_the_old_and_the_claude_data_file_is_listed_once()
    {
        var entry = new { mcpServers = new Dictionary<string, object> { ["unityMCP"] = new { command = @"C:\Tools\uvx.exe", args = new[] { "mcp-for-unity" } } } };
        Write(@"AppData\Roaming\Claude\claude_desktop_config.json", entry);
        Write(@"AppData\Local\Claude-Data\claude_a\claude_desktop_config.json", entry);
        Write(@"AppData\Local\Claude-Data\claude_b\claude_desktop_config.json",
            new { mcpServers = new Dictionary<string, object> { ["other"] = new { command = @"C:\Tools\other.exe" } } });

        var result = ServerDiscovery.Scan(Folders);

        Assert.Equal(["other", "unitymcp"], result.Servers.Select(server => server.Name).Order(StringComparer.Ordinal));
        Assert.Equal(["Claude Desktop"], Assert.Single(result.Servers, server => server.Name == "unitymcp").Sources);
        Assert.Empty(result.Problems);
    }

    public void Dispose() => Directory.Delete(_profile, recursive: true);

    private void Write(string relativePath, object content)
    {
        var path = Path.Combine(_profile, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(content));
    }
}
