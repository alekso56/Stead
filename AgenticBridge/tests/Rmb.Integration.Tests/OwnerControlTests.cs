using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Rmb.TestSupport;

namespace Rmb.Integration.Tests;

/// <summary>S4 Disconnect, S5 approvals, S6 activity log, S12 idle timeout, N7 defaults, S7 elevation. Contract M2b-C1 §4.</summary>
[Collection(RelayCollection.Name)]
public sealed class OwnerControlTests(RelayContainer relay) : IAsyncLifetime
{
    private const string PlantedPassword = "Hunter2-Planted-x91";
    private const string PlantedToken = "ghp_PlantedTokenValue0123456789abcdefABCD";
    private static readonly TimeSpan Wait = TestChain.StartupTimeout;

    private TestChain? _chain;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task T_S5_08_a_terminal_command_waits_for_the_owner_who_can_deny_or_allow_it()
    {
        var client = await StartAsync(new() { ["terminalEnabled"] = true });

        var first = RunAsync(client, "Write-Output 'rmb-terminal-ok'");
        var (number, arguments) = await WaitForApprovalAsync("terminal", "run_command");
        Assert.Contains("rmb-terminal-ok", arguments);
        await Host.WriteLineAsync($"deny {number}");
        await Host.WaitForLineAsync($"^APPROVAL {number} DENIED owner$", Wait);
        var denied = await first.WaitAsync(Wait, Ct);
        Assert.True(denied.IsError);
        Assert.Contains("denied", ToolResults.Text(denied), StringComparison.OrdinalIgnoreCase);

        var second = RunAsync(client, "Write-Output 'rmb-terminal-ok'");
        (number, _) = await WaitForApprovalAsync("terminal", "run_command");
        await Host.WriteLineAsync($"allow {number}");
        await Host.WaitForLineAsync($"^APPROVAL {number} ALLOWED once$", Wait);
        var allowed = await second.WaitAsync(Wait, Ct);
        Assert.True(allowed.IsError != true, ToolResults.Text(allowed));
        Assert.Contains("rmb-terminal-ok", ToolResults.Text(allowed));
    }

    [Fact]
    public async Task T_S5_09_an_unanswered_approval_is_denied_after_the_timeout()
    {
        var client = await StartAsync(new() { ["terminalEnabled"] = true, ["approvalTimeoutSeconds"] = 3 });

        var call = RunAsync(client, "Write-Output 'never runs'");
        var (number, _) = await WaitForApprovalAsync("terminal", "run_command");
        await Host.WaitForLineAsync($"^APPROVAL {number} DENIED timeout$", TimeSpan.FromSeconds(15));
        var result = await call.WaitAsync(Wait, Ct);

        Assert.True(result.IsError);
        Assert.Contains("timed out", ToolResults.Text(result), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task T_S5_10_always_allows_the_tool_for_the_rest_of_the_session_and_reads_never_ask()
    {
        var client = await StartAsync(new() { ["terminalEnabled"] = true });

        var first = RunAsync(client, "Write-Output 'one'");
        var (number, _) = await WaitForApprovalAsync("terminal", "run_command");
        await Host.WriteLineAsync($"always {number}");
        await Host.WaitForLineAsync($"^APPROVAL {number} ALLOWED session$", Wait);
        Assert.Contains("one", ToolResults.Text(await first.WaitAsync(Wait, Ct)));

        var second = await RunAsync(client, "Write-Output 'two'").WaitAsync(Wait, Ct);
        var read = await _chain!.ReadHelloAsync(client, Ct);

        Assert.Contains("two", ToolResults.Text(second));
        Assert.Equal(TestChain.HelloContent, ToolResults.Text(read));
        Assert.Equal(1, CountApprovalRequests());
    }

    [Fact]
    public async Task T_N7_07_by_default_there_are_no_write_tools_and_no_terminal()
    {
        var client = await StartAsync([]);

        var names = (await client.ListToolsAsync(cancellationToken: Ct)).Select(tool => tool.Name).ToArray();

        Assert.Contains($"{_chain!.Alias}_files_read_file", names);
        Assert.DoesNotContain(names, name => name.Contains("write_file") || name.Contains("create_folder") || name.EndsWith("_move"));
        Assert.DoesNotContain(names, name => name.Contains("_terminal_"));
    }

    [Fact]
    public async Task T_N7_08_with_writing_turned_on_a_write_asks_first()
    {
        var client = await StartAsync(new() { ["filesWritable"] = true });
        var target = Path.Combine(_chain!.SharedFolder, "written.txt");

        var call = client.CallToolAsync(
            $"{_chain.Alias}_files_write_file",
            new Dictionary<string, object?> { ["path"] = target, ["content"] = "written by the AI" },
            cancellationToken: Ct).AsTask();
        var (number, _) = await WaitForApprovalAsync("files", "write_file");
        Assert.False(File.Exists(target), "The file was written before the owner allowed it");
        await Host.WriteLineAsync($"allow {number}");
        var result = await call.WaitAsync(Wait, Ct);

        Assert.True(result.IsError != true, ToolResults.Text(result));
        Assert.Equal("written by the AI", await File.ReadAllTextAsync(target, Ct));
    }

    [Fact]
    public async Task T_S4_04_disconnect_stops_calls_within_2_seconds_and_sharing_stays_paused_until_resume()
    {
        var client = await StartAsync([]);

        await Host.WriteLineAsync("disconnect");
        await Host.WaitForLineAsync("^SHARING PAUSED$", Wait);
        var stopwatch = Stopwatch.StartNew();
        await _chain!.ReadHelloExpectingFailureAsync(client);
        stopwatch.Stop();
        Assert.True(stopwatch.Elapsed <= TimeSpan.FromSeconds(2), $"Took {stopwatch.Elapsed}");

        await Task.Delay(TimeSpan.FromSeconds(10), Ct);
        await _chain.ReadHelloExpectingFailureAsync(client);

        // The pause survives a restart of the Host.
        await _chain.StopHostAsync();
        await _chain.StartHostAsync();
        await Host.WaitForLineAsync("^SHARING PAUSED$", TimeSpan.FromSeconds(5));
        await Task.Delay(TimeSpan.FromSeconds(5), Ct);
        await _chain.ReadHelloExpectingFailureAsync(client);

        await Host.WriteLineAsync("resume");
        await Host.WaitForLineAsync("^SHARING RESUMED$", Wait);
        var elapsed = await _chain.ReadHelloUntilItWorksAsync(client, TimeSpan.FromSeconds(60));
        Assert.True(elapsed <= TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task T_S12_01_an_idle_session_closes_its_grants_end_and_the_bridge_reconnects()
    {
        var client = await StartAsync(new() { ["terminalEnabled"] = true, ["idleTimeoutSeconds"] = 5 });
        var first = RunAsync(client, "Write-Output 'one'");
        var (number, _) = await WaitForApprovalAsync("terminal", "run_command");
        await Host.WriteLineAsync($"always {number}");
        await first.WaitAsync(Wait, Ct);

        await Host.WaitForLineAsync($"^SESSION CLOSED {_chain!.BridgeDeviceId} idle$", TimeSpan.FromSeconds(30));
        await _chain.ReadHelloUntilItWorksAsync(client, TimeSpan.FromSeconds(60));
        var again = RunAsync(client, "Write-Output 'two'");
        (number, _) = await WaitForApprovalAsync("terminal", "run_command");
        await Host.WriteLineAsync($"allow {number}");

        Assert.Contains("two", ToolResults.Text(await again.WaitAsync(Wait, Ct)));
    }

    [Fact]
    public async Task T_S6_06_every_call_is_in_the_exported_log_and_planted_secrets_are_not()
    {
        var client = await StartAsync(new() { ["terminalEnabled"] = true });
        await _chain!.ReadHelloAsync(client, Ct);

        var deniedCall = RunAsync(client, $"Write-Output '{PlantedToken}'");
        var (number, _) = await WaitForApprovalAsync("terminal", "run_command");
        await Host.WriteLineAsync($"deny {number}");
        await deniedCall.WaitAsync(Wait, Ct);
        var allowedCall = RunAsync(client, $"$p = 'password={PlantedPassword}'; Write-Output 'done'");
        (number, _) = await WaitForApprovalAsync("terminal", "run_command");
        await Host.WriteLineAsync($"allow {number}");
        await allowedCall.WaitAsync(Wait, Ct);

        var exportPath = Path.Combine(_chain.Workspace, "activity.csv");
        await Host.WriteLineAsync($"export {exportPath}");
        var exported = await Host.WaitForLineAsync($@"^EXPORTED (\d+) {Regex.Escape(exportPath)}$", Wait);
        var csv = await File.ReadAllTextAsync(exportPath, Ct);

        Assert.True(int.Parse(exported.Groups[1].Value) >= 3, csv);
        Assert.Contains("files,read_file", csv);
        Assert.Contains("terminal,run_command", csv);
        Assert.Contains("denied,owner,denied", csv);
        Assert.Contains("allowed,owner,ok", csv);
        Assert.Contains("allowed,policy,ok", csv);
        Assert.Contains(_chain.BridgeDeviceId, csv);
        Assert.DoesNotContain(PlantedToken, csv);
        Assert.DoesNotContain(PlantedPassword, csv);
        foreach (var file in Directory.EnumerateFiles(_chain.HostData, "*", SearchOption.AllDirectories))
        {
            var bytes = ReadShared(file);
            Assert.False(bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(PlantedPassword)) >= 0, $"{file} holds the planted password");
            Assert.False(bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(PlantedToken)) >= 0, $"{file} holds the planted token");
        }
    }

    [Fact]
    public void T_S7_01_the_executables_never_ask_for_elevation()
    {
        string[] executables =
        [
            RepositoryPaths.Executable("Rmb.Host", "Rmb.Host.exe"),
            RepositoryPaths.Executable("Rmb.Bridge.App", "Rmb.Bridge.exe"),
            RepositoryPaths.Executable("Rmb.Bridge.Shim", "rmb-mcp.exe"),
        ];

        foreach (var executable in executables)
        {
            var text = Encoding.ASCII.GetString(File.ReadAllBytes(executable));
            Assert.Contains("asInvoker", text);
            Assert.DoesNotContain("requireAdministrator", text);
            Assert.DoesNotContain("highestAvailable", text);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_chain is not null)
        {
            await _chain.DisposeAsync();
        }
    }

    private ConsoleProcess Host => _chain!.Host!;

    private async Task<McpClient> StartAsync(Dictionary<string, object?> hostSettings)
    {
        _chain = new TestChain(relay.RelayUrl, extraHostSettings: hostSettings);
        await _chain.StartHostAsync();
        await _chain.PairAsync();
        var client = await _chain.ConnectThroughShimAsync();
        await _chain.ReadHelloUntilItWorksAsync(client, Wait);
        return client;
    }

    private Task<CallToolResult> RunAsync(McpClient client, string command) =>
        client.CallToolAsync(
            $"{_chain!.Alias}_terminal_run_command",
            new Dictionary<string, object?> { ["command"] = command },
            cancellationToken: Ct).AsTask();

    private async Task<(string Number, string Arguments)> WaitForApprovalAsync(string server, string tool)
    {
        var match = await Host.WaitForLineAsync($@"^APPROVAL (\d+) {_chain!.BridgeDeviceId} {server} {tool} (.*)$", Wait);
        return (match.Groups[1].Value, match.Groups[2].Value);
    }

    private int CountApprovalRequests() =>
        Host.DrainOutput().Count(line => Regex.IsMatch(line, @"^APPROVAL \d+ [0-9a-f]{32} "));

    private static byte[] ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}
