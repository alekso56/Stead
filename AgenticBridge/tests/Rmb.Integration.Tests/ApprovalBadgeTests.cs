using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Rmb.TestSupport;

namespace Rmb.Integration.Tests;

/// <summary>FS I5 approval.pending end to end: the Bridge learns when the owner has an approval open. Contract M3e-C1 §1.2–§1.3.</summary>
[Collection(RelayCollection.Name)]
public sealed class ApprovalBadgeTests(RelayContainer relay) : IAsyncLifetime
{
    private static readonly TimeSpan Wait = TestChain.StartupTimeout;
    private static readonly TimeSpan Follow = TimeSpan.FromSeconds(5);

    private TestChain? _chain;
    private ConsoleProcess? _service;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task T_BADGE_07_the_bridge_counts_open_approvals_and_drops_to_zero_after_each_answer()
    {
        _chain = new TestChain(relay.RelayUrl, extraHostSettings: new Dictionary<string, object?> { ["terminalEnabled"] = true });
        await _chain.StartHostAsync();
        await _chain.PairAsync();

        // The shim uses this already running service for the same data folder.
        _service = ConsoleProcess.Start(TestChain.BridgeExecutable, "serve", "--data-dir", _chain.BridgeData);
        var client = await _chain.ConnectThroughShimAsync();
        await _chain.ReadHelloUntilItWorksAsync(client, Wait);
        var alias = _chain.Alias;

        var allowed = RunAsync(client, "Write-Output 'rmb-badge-ok'");
        var number = await WaitForApprovalAsync();
        await _service.WaitForLineAsync($"^TARGET {alias} APPROVALS 1$", Follow);
        await _chain.Host!.WriteLineAsync($"allow {number}");
        await _chain.Host.WaitForLineAsync($"^APPROVAL {number} ALLOWED once$", Wait);
        await _service.WaitForLineAsync($"^TARGET {alias} APPROVALS 0$", Follow);
        var result = await allowed.WaitAsync(Wait, Ct);
        Assert.True(result.IsError != true, ToolResults.Text(result));

        var denied = RunAsync(client, "Write-Output 'never runs'");
        number = await WaitForApprovalAsync();
        await _service.WaitForLineAsync($"^TARGET {alias} APPROVALS 1$", Follow);
        await _chain.Host.WriteLineAsync($"deny {number}");
        await _chain.Host.WaitForLineAsync($"^APPROVAL {number} DENIED owner$", Wait);
        await _service.WaitForLineAsync($"^TARGET {alias} APPROVALS 0$", Follow);
        Assert.True((await denied.WaitAsync(Wait, Ct)).IsError);
    }

    public async ValueTask DisposeAsync()
    {
        if (_chain is not null)
        {
            await _chain.DisposeAsync();
        }

        if (_service is not null)
        {
            await _service.DisposeAsync();
        }
    }

    private Task<CallToolResult> RunAsync(McpClient client, string command) =>
        client.CallToolAsync(
            $"{_chain!.Alias}_terminal_run_command",
            new Dictionary<string, object?> { ["command"] = command },
            cancellationToken: Ct).AsTask();

    private async Task<string> WaitForApprovalAsync()
    {
        var match = await _chain!.Host!.WaitForLineAsync(
            $@"^APPROVAL (\d+) {_chain.BridgeDeviceId} terminal run_command (.*)$", Wait);
        return match.Groups[1].Value;
    }
}
