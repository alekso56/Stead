using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using Rmb.TestSupport;

namespace Rmb.Integration.Tests;

/// <summary>R16, S16, D6 and R10 through the executables. Contract M3a-C1 §3 and §4.2.</summary>
[Collection(RelayCollection.Name)]
public sealed class DiscoveryAndConnectTests(RelayContainer relay) : IAsyncLifetime
{
    private const string PlantedKey = "sk-PlantedDiscoveredKey0123456789";
    private static readonly TimeSpan Wait = TestChain.StartupTimeout;

    private readonly string _profile = Directory.CreateTempSubdirectory("rmb-profile-").FullName;
    private TestChain? _chain;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task T_R16_09_a_discovered_server_is_shared_only_after_the_owner_picks_it()
    {
        var config = Path.Combine(_profile, @"AppData\Roaming\Claude\claude_desktop_config.json");
        Directory.CreateDirectory(Path.GetDirectoryName(config)!);
        await File.WriteAllTextAsync(config, JsonSerializer.Serialize(new
        {
            mcpServers = new Dictionary<string, object>
            {
                ["Unity MCP"] = new { command = RepositoryPaths.FeatureServer, args = Array.Empty<string>(), env = new { RMB_PLANTED_KEY = PlantedKey } },
            },
        }), Ct);
        _chain = new TestChain(relay.RelayUrl, extraHostSettings: new Dictionary<string, object?> { ["discoveryProfile"] = _profile });
        await _chain.StartHostAsync();
        await _chain.PairAsync();
        var client = await _chain.ConnectThroughShimAsync();
        await _chain.ReadHelloUntilItWorksAsync(client, Wait);

        await _chain.Host!.WriteLineAsync("scan");
        var found = await _chain.Host.WaitForLineAsync(@"^FOUND ([0-9a-f]{12}) unity-mcp stdio Claude Desktop$", Wait);
        await _chain.Host.WaitForLineAsync(@"^SCAN DONE 1 0$", Wait);
        var id = found.Groups[1].Value;
        Assert.DoesNotContain(await ToolNamesAsync(client), name => name.StartsWith("annapc_unity-mcp_", StringComparison.Ordinal));

        await _chain.Host.WriteLineAsync($"share {id}");
        await _chain.Host.WaitForLineAsync("^WARNING unity-mcp runs with your rights and can reach your local network$", Wait);
        await _chain.Host.WaitForLineAsync($"^SHARED {id} unity-mcp$", Wait);
        Assert.Equal("echo: shared", await CallUntilItWorksAsync(client, "annapc_unity-mcp_echo"));

        // The choice survives a Host restart.
        await _chain.StopHostAsync();
        await _chain.StartHostAsync();
        Assert.Equal("echo: shared", await CallUntilItWorksAsync(client, "annapc_unity-mcp_echo"));

        await _chain.Host!.WriteLineAsync($"unshare {id}");
        await _chain.Host.WaitForLineAsync($"^UNSHARED {id} unity-mcp$", Wait);
        await WaitUntilAsync(
            async () => (await ToolNamesAsync(client)).All(name => !name.StartsWith("annapc_unity-mcp_", StringComparison.Ordinal)),
            "the unshared tools to disappear");

        var hostOutput = string.Join("\n", _chain.Host.DrainOutput());
        Assert.DoesNotContain(PlantedKey, hostOutput);
        foreach (var file in Directory.EnumerateFiles(_chain.BridgeData, "*", SearchOption.AllDirectories))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Assert.DoesNotContain(PlantedKey, new StreamReader(stream).ReadToEnd());
        }
    }

    [Fact]
    public async Task T_R10_10_the_bridge_connects_and_disconnects_the_ai_apps_from_the_command_line()
    {
        Directory.CreateDirectory(Path.Combine(_profile, @"AppData\Roaming\Claude"));
        Directory.CreateDirectory(Path.Combine(_profile, ".codex"));
        var toml = Path.Combine(_profile, @".codex\config.toml");
        const string Original = "model = \"gpt\"\n";
        await File.WriteAllTextAsync(toml, Original, Ct);
        var data = Path.Combine(_profile, "bridge-data");
        var bridge = RepositoryPaths.Executable("Rmb.Bridge.Shim", "Rmb.Bridge.exe");
        var shim = Path.Combine(Path.GetDirectoryName(bridge)!, "rmb-mcp.exe");

        var apps = await RunAsync(bridge, "apps", data);
        Assert.Matches("(?m)^APP claude-desktop not-connected$", apps.Output);
        Assert.Matches("(?m)^APP claude-code not-found$", apps.Output);
        Assert.Matches("(?m)^APP chatgpt not-connected$", apps.Output);

        var desktop = await RunAsync(bridge, "connect claude-desktop", data);
        Assert.Equal(0, desktop.ExitCode);
        Assert.Matches("(?m)^CONNECTED claude-desktop$", desktop.Output);
        var json = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(_profile, @"AppData\Roaming\Claude\claude_desktop_config.json"), Ct))!;
        Assert.Equal(shim, json["mcpServers"]!["rmb"]!["command"]!.GetValue<string>(), ignoreCase: true);

        var chatgpt = await RunAsync(bridge, "connect chatgpt", data);
        Assert.Equal(0, chatgpt.ExitCode);
        Assert.Matches(@"(?m)^CONNECTED chatgpt BACKUP .+\.rmb-backup-\d{8}-\d{6}$", chatgpt.Output);
        Assert.Matches("(?m)^APP chatgpt connected$", (await RunAsync(bridge, "apps", data)).Output);

        var undo = await RunAsync(bridge, "disconnect chatgpt", data);
        Assert.Equal(0, undo.ExitCode);
        Assert.Matches("(?m)^DISCONNECTED chatgpt BACKUP ", undo.Output);
        Assert.Equal(Original, await File.ReadAllTextAsync(toml, Ct));

        var nothing = await RunAsync(bridge, "connect claude-code", data);
        Assert.Equal(2, nothing.ExitCode);
        Assert.Matches("(?m)^UNCHANGED claude-code ", nothing.Output);
    }

    public async ValueTask DisposeAsync()
    {
        if (_chain is not null)
        {
            await _chain.DisposeAsync();
        }

        try
        {
            Directory.Delete(_profile, recursive: true);
        }
        catch (IOException)
        {
            // A process may hold a file for a moment.
        }
    }

    private Task<(int ExitCode, string Output)> RunAsync(string bridge, string command, string data) =>
        ConsoleProcess.RunAsync(bridge, Wait, [.. command.Split(' '), "--data-dir", data, "--profile", _profile, "--claude-cli", "none"]);

    private static async Task<string[]> ToolNamesAsync(McpClient client) =>
        (await client.ListToolsAsync(cancellationToken: Ct)).Select(tool => tool.Name).ToArray();

    private static async Task<string> CallUntilItWorksAsync(McpClient client, string tool)
    {
        var stopwatch = Stopwatch.StartNew();
        var last = string.Empty;
        while (stopwatch.Elapsed < TimeSpan.FromSeconds(60))
        {
            try
            {
                var result = await client.CallToolAsync(tool, new Dictionary<string, object?> { ["text"] = "shared" }, cancellationToken: Ct);
                if (result.IsError != true)
                {
                    return ToolResults.Text(result);
                }

                last = ToolResults.Text(result);
            }
            catch (McpException exception)
            {
                last = exception.Message;
            }

            await Task.Delay(1000, Ct);
        }

        throw new TimeoutException($"{tool} never worked; last: {last}");
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, string what)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!await condition())
        {
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(60), "Timed out waiting for " + what);
            await Task.Delay(1000, Ct);
        }
    }
}
