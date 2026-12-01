using System.Diagnostics;
using System.Text.RegularExpressions;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Rmb.TestSupport;

namespace Rmb.Integration.Tests;

/// <summary>DEV-012 through the executables: running commands without asking. Contract M3g-C1 §2.</summary>
[Collection(RelayCollection.Name)]
public sealed class NoAskTests(RelayContainer relay) : IAsyncLifetime
{
    private static readonly TimeSpan Wait = TestChain.StartupTimeout;

    // Calls that asked would wait for this long; calls that didn't ask finish well within it.
    private static readonly TimeSpan Unasked = TimeSpan.FromSeconds(30);

    private TestChain? _chain;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ConsoleProcess Host => _chain!.Host!;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task T_NOASK_40_commands_and_server_changes_run_without_asking_until_the_owner_pauses()
    {
        var client = await StartAsync(new() { ["terminalEnabled"] = true, ["aiCanAddServers"] = true, ["approvalTimeoutSeconds"] = 90 });

        await Host.WriteLineAsync("no-ask");
        await Host.WaitForLineAsync("^NO ASK STATE off$", Wait);
        await Host.WriteLineAsync("no-ask on");
        await Host.WaitForLineAsync("^NO ASK ON$", Wait);
        await Host.WriteLineAsync("no-ask");
        await Host.WaitForLineAsync("^NO ASK STATE on$", Wait);
        Host.DrainOutput();

        var first = await RunAsync(client, "Write-Output 'unasked one'").WaitAsync(Unasked, Ct);
        var second = await RunAsync(client, "Get-Date -Year 2001 | Write-Output; Write-Output 'unasked two'").WaitAsync(Unasked, Ct);
        Assert.True(first.IsError != true, ToolResults.Text(first));
        Assert.Contains("unasked one", ToolResults.Text(first));
        Assert.True(second.IsError != true, ToolResults.Text(second));
        Assert.Contains("unasked two", ToolResults.Text(second));

        var add = await client.CallToolAsync($"{_chain!.Alias}_servers_add_server",
            new Dictionary<string, object?> { ["name"] = "aifix", ["program"] = RepositoryPaths.FeatureServer },
            cancellationToken: Ct).AsTask().WaitAsync(Unasked, Ct);
        Assert.True(add.IsError != true, ToolResults.Text(add));
        await Host.WaitForLineAsync($"^SERVER ADDED aifix ai {_chain.BridgeDeviceId}$", Wait);

        // The Host reconnects to load the new server's tools; that is not the AI disconnecting.
        await Host.WaitForLineAsync($"^SESSION CLOSED {_chain.BridgeDeviceId} catalog$", Wait);
        await Host.WriteLineAsync("no-ask");
        await Host.WaitForLineAsync("^NO ASK STATE on$", Wait);
        Assert.Contains("after restart", await RunUnaskedUntilItWorksAsync(client, "Write-Output 'after restart'"));
        Assert.DoesNotContain(Host.DrainOutput(), line => Regex.IsMatch(line, @"^APPROVAL \d+ ") || line.StartsWith("NO ASK OFF", StringComparison.Ordinal));

        var export = Path.Combine(_chain.Workspace, "activity.csv");
        await Host.WriteLineAsync($"export {export}");
        await Host.WaitForLineAsync("^EXPORTED ", Wait);
        var csv = await File.ReadAllTextAsync(export, Ct);
        Assert.Contains("unasked one", csv);
        Assert.Contains(",mode,", csv);

        await Host.WriteLineAsync("disconnect");
        await Host.WaitForLineAsync("^NO ASK OFF paused$", Wait);
        await Host.WaitForLineAsync("^SHARING PAUSED$", Wait);
        await Host.WriteLineAsync("resume");
        await Host.WaitForLineAsync("^SHARING RESUMED$", Wait);
        await Host.WriteLineAsync("no-ask");
        await Host.WaitForLineAsync("^NO ASK STATE off$", Wait);

        var asked = await RunAskedAsync(client, "Write-Output 'asked'");
        Assert.True(asked.IsError);
    }

    [Fact]
    public async Task T_NOASK_41_the_mode_ends_with_the_session()
    {
        var client = await StartAsync(new() { ["terminalEnabled"] = true, ["idleTimeoutSeconds"] = 15, ["approvalTimeoutSeconds"] = 90 });

        await Host.WriteLineAsync("no-ask on");
        await Host.WaitForLineAsync("^NO ASK ON$", Wait);
        Host.DrainOutput();
        Assert.Contains("unasked", await RunUnaskedUntilItWorksAsync(client, "Write-Output 'unasked'"));
        Assert.DoesNotContain(Host.DrainOutput(), line => Regex.IsMatch(line, @"^APPROVAL \d+ "));

        await Host.WaitForLineAsync($"^SESSION CLOSED {_chain!.BridgeDeviceId} ", Wait);
        await Host.WaitForLineAsync("^NO ASK OFF session_closed$", Wait);
        await Host.WriteLineAsync("no-ask");
        await Host.WaitForLineAsync("^NO ASK STATE off$", Wait);

        var asked = await RunAskedAsync(client, "Write-Output 'asked'");
        Assert.True(asked.IsError);
    }

    [Fact]
    public async Task T_NOASK_42_without_terminal_the_mode_cannot_be_turned_on()
    {
        await StartAsync([]);

        await Host.WriteLineAsync("no-ask on");
        await Host.WaitForLineAsync("^NO ASK PROBLEM Share Terminal first\\.$", Wait);
        await Host.WriteLineAsync("no-ask");
        await Host.WaitForLineAsync("^NO ASK STATE off$", Wait);
    }

    public async ValueTask DisposeAsync()
    {
        if (_chain is not null)
        {
            await _chain.DisposeAsync();
        }
    }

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

    // Runs a command that must not ask; retries while the Bridge reconnects. The caller checks for APPROVAL lines.
    private async Task<string> RunUnaskedUntilItWorksAsync(McpClient client, string command)
    {
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                var result = await RunAsync(client, command).WaitAsync(Unasked, Ct);
                if (result.IsError != true)
                {
                    return ToolResults.Text(result);
                }
            }
            catch (McpException) when (stopwatch.Elapsed < Wait)
            {
                // The session is reconnecting.
            }

            Assert.True(stopwatch.Elapsed < Wait, $"{command} never ran");
            await Task.Delay(1000, Ct);
        }
    }

    // Runs a command that must ask the owner; the owner denies it. Retries while the Bridge reconnects.
    // Only one line reader is active at a time, so no APPROVAL line is consumed unseen.
    private async Task<CallToolResult> RunAskedAsync(McpClient client, string command)
    {
        var pattern = $@"^APPROVAL (\d+) {_chain!.BridgeDeviceId} terminal run_command (.*)$";
        var stopwatch = Stopwatch.StartNew();
        var call = RunAsync(client, command);
        while (true)
        {
            Assert.True(stopwatch.Elapsed < Wait, $"{command} was never asked about");
            if (call.IsCompleted)
            {
                try
                {
                    var result = await call;
                    Assert.True(result.IsError == true, $"The command ran without asking: {ToolResults.Text(result)}");
                }
                catch (McpException)
                {
                    // The session is reconnecting.
                }

                await Task.Delay(1000, Ct);
                call = RunAsync(client, command);
                continue;
            }

            try
            {
                var match = await Host.WaitForLineAsync(pattern, TimeSpan.FromSeconds(1));
                await Host.WriteLineAsync($"deny {match.Groups[1].Value}");
                return await call.WaitAsync(Wait, Ct);
            }
            catch (TimeoutException)
            {
                // No approval yet; check the call again.
            }
        }
    }
}
