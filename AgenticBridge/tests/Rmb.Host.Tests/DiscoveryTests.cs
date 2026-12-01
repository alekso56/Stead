using System.Security.Cryptography;
using System.Text;
using Rmb.Host.Discovery;
using Rmb.RelayClient;

namespace Rmb.Host.Tests;

/// <summary>R16 and S16: discovery of MCP servers configured for other apps. Contract M3a-C1 §2.</summary>
public sealed class DiscoveryTests : IDisposable
{
    private const string PlantedKey = "sk-PlantedDiscoveryKey0123456789abc";
    private const string PlantedToken = "PlantedCodexToken-7781";

    private readonly string _profile = Directory.CreateTempSubdirectory("rmb-discovery-").FullName;

    private UserFolders Folders => UserFolders.UnderProfile(_profile);

    private string Project => Path.Combine(_profile, "proj");

    [Fact]
    public void T_R16_01_servers_from_every_app_are_found_with_name_source_and_type()
    {
        WriteAll();

        var result = ServerDiscovery.Scan(Folders);

        AssertFound(result, "unity-mcp", "Claude Desktop", "stdio");
        AssertFound(result, "storeonly", "Claude Desktop", "stdio");
        AssertFound(result, "projsrv", "Claude Code", "stdio");
        AssertFound(result, "dotmcp", "Claude Code project", "stdio");
        AssertFound(result, "codexsrv", "Codex", "stdio");
        AssertFound(result, "local", "Codex", "http");
        AssertFound(result, "vsc", "VS Code", "stdio");
        AssertFound(result, "cursorsrv", "Cursor", "stdio");
    }

    [Fact]
    public void T_R16_02_the_same_server_in_several_apps_is_listed_once_with_every_source()
    {
        WriteAll();

        var unity = Assert.Single(ServerDiscovery.Scan(Folders).Servers, server => server.Name == "unity-mcp");

        Assert.Equal(["Claude Desktop", "Claude Code"], unity.Sources);
        Assert.Equal(@"C:\Tools\uvx.exe", unity.Server.Command);
        Assert.Equal(["mcp-for-unity"], unity.Server.Args!);
    }

    [Fact]
    public void T_R16_03_the_bridge_itself_is_never_offered()
    {
        WriteAll();

        var result = ServerDiscovery.Scan(Folders);

        Assert.DoesNotContain(result.Servers, server =>
            (server.Server.Command ?? string.Empty).EndsWith("rmb-mcp.exe", StringComparison.OrdinalIgnoreCase)
            || (server.Server.Command ?? string.Empty).EndsWith("Rmb.Bridge.exe", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void T_R16_04_a_malformed_file_is_reported_without_its_content_and_scanning_goes_on()
    {
        WriteAll();
        File.WriteAllText(Path.Combine(_profile, ".cursor", "mcp.json"), "{ this is not json " + PlantedKey);

        var result = ServerDiscovery.Scan(Folders);

        var problem = Assert.Single(result.Problems);
        Assert.Equal(Path.Combine(_profile, ".cursor", "mcp.json"), problem.File);
        Assert.DoesNotContain("this is not json", problem.Reason);
        Assert.DoesNotContain(PlantedKey, problem.Reason);
        Assert.Contains(result.Servers, server => server.Name == "codexsrv");
    }

    [Fact]
    public void T_R16_05_names_are_made_valid_and_unique()
    {
        WriteAll();

        var names = ServerDiscovery.Scan(Folders).Servers.Select(server => server.Name).ToArray();

        Assert.Contains("git-hub-", names);
        Assert.Contains("files-2", names);
        Assert.DoesNotContain("files", names);
        Assert.Equal(names.Length, names.Distinct().Count());
        Assert.All(names, name => Assert.Matches("^[a-z0-9][a-z0-9_-]{0,31}$", name));
    }

    [Fact]
    public void T_R16_06_a_remote_url_is_listed_but_not_shareable_and_a_local_url_is()
    {
        WriteAll();

        var servers = ServerDiscovery.Scan(Folders).Servers;

        Assert.Equal("only servers on this PC can be shared", Assert.Single(servers, server => server.Name == "remote").NotShareableReason);
        var local = Assert.Single(servers, server => server.Name == "local");
        Assert.Null(local.NotShareableReason);
        Assert.Equal("http://127.0.0.1:9000/mcp", local.Server.Url);
    }

    [Fact]
    public void T_R16_07_ids_follow_the_formula_and_are_stable()
    {
        WriteAll();

        var first = ServerDiscovery.Scan(Folders).Servers;
        var second = ServerDiscovery.Scan(Folders).Servers;

        Assert.Equal(first.Select(server => (server.Id, server.Name)).Order(), second.Select(server => (server.Id, server.Name)).Order());
        var unity = Assert.Single(first, server => server.Name == "unity-mcp");
        Assert.Equal(Id("stdio\n" + @"c:\tools\uvx.exe" + "\n" + "mcp-for-unity"), unity.Id);
        Assert.Equal(Id("http\nhttp://127.0.0.1:9000/mcp"), Assert.Single(first, server => server.Name == "local").Id);
    }

    [Fact]
    public void T_S16_04_configuration_stays_with_the_discovered_server_for_the_host_only()
    {
        WriteAll();

        var result = ServerDiscovery.Scan(Folders);

        Assert.Equal(PlantedKey, Assert.Single(result.Servers, server => server.Name == "unity-mcp").Server.Env!["UNITY_KEY"]);
        Assert.Equal(PlantedToken, Assert.Single(result.Servers, server => server.Name == "codexsrv").Server.Env!["TOKEN"]);
        Assert.All(result.Problems, problem => Assert.DoesNotContain(PlantedKey, problem.Reason));
    }

    [Fact]
    public void T_R16_08_discovery_never_changes_the_files_it_reads()
    {
        WriteAll();
        var before = Directory.EnumerateFiles(_profile, "*", SearchOption.AllDirectories).ToDictionary(path => path, path => File.ReadAllBytes(path));

        ServerDiscovery.Scan(Folders);

        var after = Directory.EnumerateFiles(_profile, "*", SearchOption.AllDirectories).ToArray();
        Assert.Equal(before.Keys.Order(), after.Order());
        Assert.All(after, path => Assert.Equal(before[path], File.ReadAllBytes(path)));
    }

    [Fact]
    public void T_R16_08_an_empty_profile_finds_nothing_and_reports_nothing()
    {
        var result = ServerDiscovery.Scan(Folders);

        Assert.Empty(result.Servers);
        Assert.Empty(result.Problems);
    }

    public void Dispose() => Directory.Delete(_profile, recursive: true);

    private void WriteAll()
    {
        Write(@"AppData\Roaming\Claude\claude_desktop_config.json", """
            {"mcpServers": {
              "Unity MCP": {"command": "C:\\Tools\\uvx.exe", "args": ["mcp-for-unity"], "env": {"UNITY_KEY": "PLANTED"}},
              "rmb": {"command": "C:\\Apps\\RMB\\rmb-mcp.exe", "args": ["--data-dir", "x"]},
              "Git Hub!": {"command": "node", "args": ["gh.js"]}
            }, "theme": "dark"}
            """.Replace("PLANTED", PlantedKey));
        Write(@"AppData\Local\Packages\Claude_pzs8sxrjxfjjc\LocalCache\Roaming\Claude\claude_desktop_config.json", """
            {"mcpServers": {"storeonly": {"command": "store.exe"}}}
            """);
        Write(".claude.json", """
            {"mcpServers": {"unity": {"type": "stdio", "command": "C:\\Tools\\uvx.exe", "args": ["mcp-for-unity"]},
                            "bridge": {"type": "stdio", "command": "D:\\x\\Rmb.Bridge.exe", "args": ["serve"]}},
             "projects": {"PROJECT": {"mcpServers": {"projsrv": {"command": "p.exe"}}}}}
            """.Replace("PROJECT", Project.Replace("\\", "\\\\")));
        Write(@"proj\.mcp.json", """{"mcpServers": {"dotmcp": {"command": "d.exe", "args": ["--x"]}}}""");
        Write(@".codex\config.toml", $$"""
            model = "x"

            [mcp_servers.codexsrv]
            command = 'c.exe'
            args = ['-x']
            env = { TOKEN = '{{PlantedToken}}' }

            [mcp_servers.remote]
            url = 'https://example.com/mcp'

            [mcp_servers.local]
            url = 'http://127.0.0.1:9000/mcp'
            """);
        Write(@"AppData\Roaming\Code\User\mcp.json", """
            {"servers": {"vsc": {"type": "stdio", "command": "v.exe"}, "files": {"type": "stdio", "command": "f.exe"}}}
            """);
        Write(@".cursor\mcp.json", """{"mcpServers": {"cursorsrv": {"command": "cur.exe"}}}""");
    }

    private void Write(string relativePath, string content)
    {
        var path = Path.Combine(_profile, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static void AssertFound(DiscoveryResult result, string name, string source, string type)
    {
        var server = Assert.Single(result.Servers, server => server.Name == name);
        Assert.Contains(source, server.Sources);
        Assert.Equal(type, server.Server.Type);
    }

    private static string Id(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..12];
}
