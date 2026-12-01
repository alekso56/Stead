using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Rmb.TestSupport;

namespace Rmb.Integration.Tests;

/// <summary>DEV-008 and DEV-010 through the executables: servers the owner or the AI adds. Contract M3f-C1 §3 and §6.</summary>
[Collection(RelayCollection.Name)]
public sealed class AddedServerTests(RelayContainer relay) : IAsyncLifetime
{
    private const string PlantedKey = "sk-PlantedAddedServerKey0123456789";
    private static readonly TimeSpan Wait = TestChain.StartupTimeout;

    private TestChain? _chain;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ConsoleProcess Host => _chain!.Host!;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task T_ADD_40_the_owner_adds_changes_and_removes_a_server_from_the_console()
    {
        var client = await StartAsync(new Dictionary<string, object?>());

        await Host.WriteLineAsync("add-server " + Draft("Bad Name", program: @"C:\missing\nothing.exe"));
        await Host.WaitForLineAsync("^SERVER PROBLEM name Use up to 32 lowercase letters, digits, - and _, starting with a letter or digit\\.$", Wait);
        await Host.WaitForLineAsync("^SERVER PROBLEM program The program wasn't found\\. Choose it with Browse or enter its full path\\.$", Wait);

        await Host.WriteLineAsync("add-server " + Draft("fixture", environment: new() { ["RMB_PLANTED_KEY"] = PlantedKey }));
        await Host.WaitForLineAsync("^WARNING fixture runs with your rights and can reach your local network$", Wait);
        await Host.WaitForLineAsync("^SERVER ADDED fixture owner$", Wait);
        Assert.Equal("echo: shared", await CallUntilItWorksAsync(client, "annapc_fixture_echo", new() { ["text"] = "shared" }));
        Assert.Equal("set", await CallUntilItWorksAsync(client, "annapc_fixture_env_check", new() { ["name"] = "RMB_PLANTED_KEY" }));

        await Host.WriteLineAsync("servers");
        await Host.WaitForLineAsync("^SERVER fixture owner program -$", Wait);
        await Host.WaitForLineAsync("^SERVERS 1$", Wait);

        // Kept in the Host's own file, so a restart keeps it.
        await _chain!.StopHostAsync();
        await _chain.StartHostAsync();
        Assert.Equal("echo: shared", await CallUntilItWorksAsync(client, "annapc_fixture_echo", new() { ["text"] = "shared" }));

        await Host.WriteLineAsync("change-server fixture " + Draft("fixture"));
        await Host.WaitForLineAsync("^SERVER CHANGED fixture owner$", Wait);
        await WaitUntilAsync(async () => await TryCallAsync(client, "annapc_fixture_env_check", new() { ["name"] = "RMB_PLANTED_KEY" }) == "not set",
            "the changed server to run without the variable");

        await Host.WriteLineAsync("remove-server fixture");
        await Host.WaitForLineAsync("^SERVER REMOVED fixture owner$", Wait);
        await WaitUntilAsync(async () => (await ToolNamesAsync(client)).All(name => !name.StartsWith("annapc_fixture_", StringComparison.Ordinal)),
            "the removed server's tools to disappear");
        await Host.WriteLineAsync("remove-server fixture");
        await Host.WaitForLineAsync("^SERVER PROBLEM name There is no server called fixture that you or the AI added\\.$", Wait);

        var export = Path.Combine(_chain.Workspace, "activity.csv");
        await Host.WriteLineAsync($"export {export}");
        await Host.WaitForLineAsync("^EXPORTED ", Wait);
        var activity = await File.ReadAllTextAsync(export, Ct);
        Assert.Contains("add_server", activity);
        Assert.Contains("remove_server", activity);

        AssertNotStored(PlantedKey, string.Join("\n", Host.DrainOutput()), activity);
    }

    [Fact]
    public async Task T_ADD_41_the_ai_adds_its_own_server_only_with_the_owners_approval_every_time()
    {
        var client = await StartAsync(new Dictionary<string, object?> { ["terminalEnabled"] = true, ["aiCanAddServers"] = true });
        Assert.Superset(
            new HashSet<string>(["annapc_servers_list_servers", "annapc_servers_add_server", "annapc_servers_change_server", "annapc_servers_remove_server"]),
            (await ToolNamesAsync(client)).ToHashSet());

        await Host.WriteLineAsync("add-server " + Draft("mine"));
        await Host.WaitForLineAsync("^SERVER ADDED mine owner$", Wait);
        Assert.Equal("echo: shared", await CallUntilItWorksAsync(client, "annapc_mine_echo", new() { ["text"] = "shared" }));

        // A bad request is refused without asking the owner.
        var bad = await CallAsync(client, "annapc_servers_add_server", new() { ["name"] = "Bad Name", ["program"] = RepositoryPaths.FeatureServer });
        Assert.True(bad.IsError);
        Assert.Contains("Use up to 32 lowercase letters", ToolResults.Text(bad));

        var add = new Dictionary<string, object?>
        {
            ["name"] = "aifix",
            ["program"] = RepositoryPaths.FeatureServer,
            ["environment"] = new Dictionary<string, string> { ["RMB_PLANTED_KEY"] = PlantedKey },
        };

        // Denied: nothing changes.
        var denied = CallAsync(client, "annapc_servers_add_server", add);
        await AnswerAsync("add_server", "deny");
        Assert.True((await denied).IsError);
        await Host.WriteLineAsync("servers");
        await Host.WaitForLineAsync("^SERVERS 1$", Wait);

        // "Always" counts as once and stores no rule.
        var added = CallAsync(client, "annapc_servers_add_server", add);
        await AnswerAsync("add_server", "remember");
        var addResult = await added;
        Assert.False(addResult.IsError, ToolResults.Text(addResult));
        Assert.Equal("Added aifix. Its tools appear after the connection restarts, within a few seconds.", ToolResults.Text(addResult));
        await Host.WaitForLineAsync($"^SERVER ADDED aifix ai {_chain!.BridgeDeviceId}$", Wait);
        await Host.WriteLineAsync("rules");
        await Host.WaitForLineAsync("^RULES 0$", Wait);
        Assert.Equal("echo: shared", await CallUntilItWorksAsync(client, "annapc_aifix_echo", new() { ["text"] = "shared" }));
        Assert.Equal("set", await CallUntilItWorksAsync(client, "annapc_aifix_env_check", new() { ["name"] = "RMB_PLANTED_KEY" }));

        var list = JsonNode.Parse(ToolResults.Text(await CallUntilItWorksResultAsync(client, "annapc_servers_list_servers", [])))!.AsArray();
        var mine = list.Single(entry => (string?)entry!["name"] == "mine")!.AsObject();
        var aifix = list.Single(entry => (string?)entry!["name"] == "aifix")!.AsObject();
        Assert.Equal("owner", (string?)mine["origin"]);
        Assert.False(mine.ContainsKey("program"));
        Assert.Equal("ai", (string?)aifix["origin"]);
        Assert.Equal("program", (string?)aifix["kind"]);
        Assert.Equal(RepositoryPaths.FeatureServer, (string?)aifix["program"]);
        Assert.Equal(["RMB_PLANTED_KEY"], aifix["variables"]!.AsArray().Select(name => (string?)name));
        Assert.Contains(list, entry => (string?)entry!["name"] == "files" && (string?)entry["origin"] == "built-in");
        Assert.DoesNotContain(PlantedKey, list.ToJsonString());

        // The owner's server is not the AI's to change.
        var refused = await CallAsync(client, "annapc_servers_change_server", new() { ["name"] = "mine", ["program"] = RepositoryPaths.FeatureServer });
        Assert.True(refused.IsError);
        Assert.Equal("mine was added by this PC's owner. Only servers an AI added can be changed or removed here.", ToolResults.Text(refused));

        // Every change asks again.
        var removed = CallAsync(client, "annapc_servers_remove_server", new() { ["name"] = "aifix" });
        await AnswerAsync("remove_server", "allow");
        Assert.Equal("Removed aifix.", ToolResults.Text(await removed));
        await Host.WaitForLineAsync($"^SERVER REMOVED aifix ai {_chain.BridgeDeviceId}$", Wait);
        await WaitUntilAsync(async () => (await ToolNamesAsync(client)).All(name => !name.StartsWith("annapc_aifix_", StringComparison.Ordinal)),
            "the removed server's tools to disappear");

        var export = Path.Combine(_chain.Workspace, "activity.csv");
        await Host.WriteLineAsync($"export {export}");
        await Host.WaitForLineAsync("^EXPORTED ", Wait);
        AssertNotStored(PlantedKey, string.Empty, await File.ReadAllTextAsync(export, Ct));
    }

    [Fact]
    public async Task T_ADD_42_without_the_owners_tick_box_the_ai_has_no_servers_tools()
    {
        var client = await StartAsync(new Dictionary<string, object?> { ["terminalEnabled"] = true, ["aiCanAddServers"] = false });

        var names = await ToolNamesAsync(client);
        Assert.Contains("annapc_terminal_run_command", names);
        Assert.DoesNotContain(names, name => name.StartsWith("annapc_servers_", StringComparison.Ordinal));
    }

    public async ValueTask DisposeAsync()
    {
        if (_chain is not null)
        {
            await _chain.DisposeAsync();
        }
    }

    private async Task<McpClient> StartAsync(Dictionary<string, object?> settings)
    {
        _chain = new TestChain(relay.RelayUrl, extraHostSettings: settings);
        await _chain.StartHostAsync();
        await _chain.PairAsync();
        var client = await _chain.ConnectThroughShimAsync();
        await _chain.ReadHelloUntilItWorksAsync(client, Wait);
        return client;
    }

    private async Task AnswerAsync(string tool, string answer)
    {
        var match = await Host.WaitForLineAsync($@"^APPROVAL (\d+) {_chain!.BridgeDeviceId} servers {tool} (.*)$", Wait);
        await Host.WriteLineAsync($"{answer} {match.Groups[1].Value}");
    }

    private void AssertNotStored(string secret, string hostOutput, string activity)
    {
        Assert.DoesNotContain(secret, hostOutput);
        Assert.DoesNotContain(secret, activity);
        foreach (var file in Directory.EnumerateFiles(_chain!.BridgeData, "*", SearchOption.AllDirectories))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Assert.DoesNotContain(secret, new StreamReader(stream).ReadToEnd());
        }
    }

    private static string Draft(string name, string? program = null, Dictionary<string, string>? environment = null) =>
        JsonSerializer.Serialize(new
        {
            name,
            kind = "program",
            program = program ?? RepositoryPaths.FeatureServer,
            arguments = Array.Empty<string>(),
            environment = environment ?? [],
        });

    private static Task<CallToolResult> CallAsync(McpClient client, string tool, Dictionary<string, object?> arguments) =>
        client.CallToolAsync(tool, arguments, cancellationToken: Ct).AsTask();

    private static async Task<string[]> ToolNamesAsync(McpClient client) =>
        (await client.ListToolsAsync(cancellationToken: Ct)).Select(tool => tool.Name).ToArray();

    private static async Task<string?> TryCallAsync(McpClient client, string tool, Dictionary<string, object?> arguments)
    {
        try
        {
            var result = await client.CallToolAsync(tool, arguments, cancellationToken: Ct);
            return result.IsError == true ? null : ToolResults.Text(result);
        }
        catch (McpException)
        {
            return null;
        }
    }

    private static async Task<string> CallUntilItWorksAsync(McpClient client, string tool, Dictionary<string, object?> arguments) =>
        ToolResults.Text(await CallUntilItWorksResultAsync(client, tool, arguments));

    private static async Task<CallToolResult> CallUntilItWorksResultAsync(McpClient client, string tool, Dictionary<string, object?> arguments)
    {
        var stopwatch = Stopwatch.StartNew();
        var last = string.Empty;
        while (stopwatch.Elapsed < TimeSpan.FromSeconds(60))
        {
            try
            {
                var result = await client.CallToolAsync(tool, arguments, cancellationToken: Ct);
                if (result.IsError != true)
                {
                    return result;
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
