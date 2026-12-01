using System.Diagnostics;
using System.Text.RegularExpressions;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Rmb.TestSupport;

namespace Rmb.Integration.Tests;

/// <summary>F2, F3 and DEV-006 through the whole chain. Contract M3bF-C1 §2.5, §4.</summary>
[Collection(RelayCollection.Name)]
public sealed class PauseAndRulesTests(RelayContainer relay) : IAsyncLifetime
{
    private static readonly TimeSpan Wait = TestChain.StartupTimeout;

    private TestChain? _chain;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ConsoleProcess Host => _chain!.Host!;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task T_F3_10_a_call_to_a_paused_pc_says_the_owner_paused_it_within_5_seconds()
    {
        var client = await StartAsync([]);

        await Host.WriteLineAsync("disconnect");
        await Host.WaitForLineAsync("^SHARING PAUSED$", Wait);
        await Task.Delay(TimeSpan.FromSeconds(2), Ct);
        var stopwatch = Stopwatch.StartNew();
        var message = await _chain!.ReadHelloExpectingFailureAsync(client);
        stopwatch.Stop();

        Assert.Contains($"Target '{_chain.Alias}' is paused by its owner.", message);
        Assert.True(stopwatch.Elapsed <= TimeSpan.FromSeconds(5), $"Took {stopwatch.Elapsed}");

        await Task.Delay(TimeSpan.FromSeconds(12), Ct);
        stopwatch.Restart();
        message = await _chain.ReadHelloExpectingFailureAsync(client);
        Assert.Contains("is paused by its owner", message);
        Assert.True(stopwatch.Elapsed <= TimeSpan.FromSeconds(5), $"Took {stopwatch.Elapsed} after a longer pause");
    }

    [Fact]
    public async Task T_F2_10_the_first_call_after_resume_works_without_retrying()
    {
        var client = await StartAsync([]);
        await Host.WriteLineAsync("disconnect");
        await Host.WaitForLineAsync("^SHARING PAUSED$", Wait);
        // Long enough for a doubling back-off to have grown past 8 seconds.
        await Task.Delay(TimeSpan.FromSeconds(20), Ct);

        await Host.WriteLineAsync("resume");
        await Host.WaitForLineAsync("^SHARING RESUMED$", Wait);
        var stopwatch = Stopwatch.StartNew();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        var result = await _chain!.ReadHelloAsync(client, limit.Token);
        stopwatch.Stop();

        Assert.True(result.IsError != true, ToolResults.Text(result));
        Assert.Equal(TestChain.HelloContent, ToolResults.Text(result));
        Assert.True(stopwatch.Elapsed <= TimeSpan.FromSeconds(10), $"Took {stopwatch.Elapsed}");
    }

    [Fact]
    public async Task T_D6_40_allow_until_disconnect_covers_only_the_approved_command()
    {
        var client = await StartAsync(new() { ["terminalEnabled"] = true });

        var first = RunAsync(client, "Write-Output 'one'");
        var (number, _) = await WaitForApprovalAsync();
        await Host.WriteLineAsync($"always {number}");
        await Host.WaitForLineAsync($"^APPROVAL {number} ALLOWED session$", Wait);
        Assert.Contains("one", ToolResults.Text(await first.WaitAsync(Wait, Ct)));

        var second = await RunAsync(client, "Write-Output 'two'").WaitAsync(Wait, Ct);
        Assert.Contains("two", ToolResults.Text(second));

        var third = RunAsync(client, "Get-Date -Year 2001 | Write-Output");
        (number, _) = await WaitForApprovalAsync();
        await Host.WriteLineAsync($"deny {number}");
        var denied = await third.WaitAsync(Wait, Ct);
        Assert.True(denied.IsError);
    }

    [Fact]
    public async Task T_D6_41_remember_saves_a_rule_that_survives_a_restart_until_the_owner_forgets_it()
    {
        var client = await StartAsync(new() { ["terminalEnabled"] = true });

        var first = RunAsync(client, "Write-Output 'one'");
        var (number, _) = await WaitForApprovalAsync();
        await Host.WriteLineAsync($"remember {number}");
        var added = await Host.WaitForLineAsync(@"^RULE ADDED ([0-9a-f]{12}) terminal run_command Write-Output$", Wait);
        var id = added.Groups[1].Value;
        await Host.WaitForLineAsync($"^APPROVAL {number} ALLOWED always$", Wait);
        Assert.Contains("one", ToolResults.Text(await first.WaitAsync(Wait, Ct)));

        await _chain!.StopHostAsync();
        await _chain.StartHostAsync();
        await _chain.ReadHelloUntilItWorksAsync(client, Wait);
        Host.DrainOutput();
        var second = await RunUntilItWorksAsync(client, "Write-Output 'two'");
        Assert.Contains("two", second);
        Assert.DoesNotContain(Host.DrainOutput(), line => Regex.IsMatch(line, @"^APPROVAL \d+ [0-9a-f]{32} "));

        await Host.WriteLineAsync("rules");
        await Host.WaitForLineAsync($"^RULE {id} {_chain.BridgeDeviceId} terminal run_command Write-Output$", Wait);
        await Host.WaitForLineAsync("^RULES 1$", Wait);
        await Host.WriteLineAsync($"forget {id}");
        await Host.WaitForLineAsync($"^RULE REMOVED {id}$", Wait);
        await Host.WriteLineAsync($"forget {id}");
        await Host.WaitForLineAsync($"^RULE UNKNOWN {id}$", Wait);

        var third = RunAsync(client, "Write-Output 'three'");
        (number, _) = await WaitForApprovalAsync();
        await Host.WriteLineAsync($"deny {number}");
        Assert.True((await third.WaitAsync(Wait, Ct)).IsError);
    }

    [Fact]
    public async Task T_D6_42_a_line_that_runs_other_code_is_asked_every_time()
    {
        var client = await StartAsync(new() { ["terminalEnabled"] = true });

        var first = RunAsync(client, "Invoke-Expression \"Write-Output 'one'\"");
        var (number, _) = await WaitForApprovalAsync();
        await Host.WriteLineAsync($"remember {number}");
        await Host.WaitForLineAsync($"^APPROVAL {number} ALLOWED once$", Wait);
        Assert.Contains("one", ToolResults.Text(await first.WaitAsync(Wait, Ct)));

        var second = RunAsync(client, "Invoke-Expression \"Write-Output 'two'\"");
        (number, _) = await WaitForApprovalAsync();
        await Host.WriteLineAsync($"deny {number}");
        Assert.True((await second.WaitAsync(Wait, Ct)).IsError);
        await Host.WriteLineAsync("rules");
        await Host.WaitForLineAsync("^RULES 0$", Wait);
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

    private async Task<string> RunUntilItWorksAsync(McpClient client, string command)
    {
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                var result = await RunAsync(client, command).WaitAsync(Wait, Ct);
                if (result.IsError != true)
                {
                    return ToolResults.Text(result);
                }
            }
            catch (McpException) when (stopwatch.Elapsed < Wait)
            {
            }

            Assert.True(stopwatch.Elapsed < Wait, $"{command} never worked");
            await Task.Delay(500, Ct);
        }
    }

    private async Task<(string Number, string Arguments)> WaitForApprovalAsync()
    {
        var match = await Host.WaitForLineAsync($@"^APPROVAL (\d+) {_chain!.BridgeDeviceId} terminal run_command (.*)$", Wait);
        return (match.Groups[1].Value, match.Groups[2].Value);
    }
}
