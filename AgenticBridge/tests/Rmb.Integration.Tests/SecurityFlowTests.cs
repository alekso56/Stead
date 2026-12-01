using System.Diagnostics;

namespace Rmb.Integration.Tests;

/// <summary>S2 consent and S4 revocation through the real executables. Contract M2a-C1 §4.</summary>
[Collection(RelayCollection.Name)]
public sealed class SecurityFlowTests(RelayContainer relay) : IAsyncLifetime
{
    private TestChain? _chain;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task T_S2_02_the_owner_denies_and_the_bridge_is_refused()
    {
        _chain = new TestChain(relay.RelayUrl);
        await _chain.StartHostAsync();
        await using var pending = await _chain.BeginPairingAsync();

        await _chain.Host!.WriteLineAsync("deny");

        await _chain.Host.WaitForLineAsync($"^PAIR DENIED {_chain.BridgeDeviceId} owner$", TestChain.StartupTimeout);
        await pending.Bridge.WaitForLineAsync("^REFUSED denied$", TestChain.StartupTimeout);
        Assert.Equal(2, await pending.Bridge.WaitForExitAsync(TestChain.StartupTimeout));
        Assert.False(TestChain.AnyJsonFileContains(_chain.HostData, _chain.BridgeDeviceId), "The Host stored a denied device");
    }

    [Fact]
    public async Task T_S2_03_an_unanswered_request_times_out_to_deny()
    {
        _chain = new TestChain(relay.RelayUrl, consentTimeoutSeconds: 3);
        await _chain.StartHostAsync();
        await using var pending = await _chain.BeginPairingAsync();
        var stopwatch = Stopwatch.StartNew();

        await _chain.Host!.WaitForLineAsync($"^PAIR DENIED {_chain.BridgeDeviceId} timeout$", TimeSpan.FromSeconds(15));
        stopwatch.Stop();
        await pending.Bridge.WaitForLineAsync("^REFUSED denied$", TestChain.StartupTimeout);

        Assert.True(stopwatch.Elapsed >= TimeSpan.FromSeconds(2), $"Denied too early: {stopwatch.Elapsed}");
        Assert.Equal(2, await pending.Bridge.WaitForExitAsync(TestChain.StartupTimeout));
    }

    [Fact]
    public async Task T_S4_02_the_owner_removes_the_bridge_and_its_next_call_fails_within_2_seconds()
    {
        _chain = new TestChain(relay.RelayUrl);
        await _chain.StartHostAsync();
        await _chain.PairAsync();
        var client = await _chain.ConnectThroughShimAsync();
        await _chain.ReadHelloUntilItWorksAsync(client, TestChain.StartupTimeout);

        await _chain.Host!.WriteLineAsync($"remove {_chain.BridgeDeviceId}");
        await _chain.Host.WaitForLineAsync($"^REMOVED {_chain.BridgeDeviceId}$", TestChain.StartupTimeout);
        var stopwatch = Stopwatch.StartNew();
        await _chain.ReadHelloExpectingFailureAsync(client);
        stopwatch.Stop();

        Assert.True(stopwatch.Elapsed <= TimeSpan.FromSeconds(2), $"Took {stopwatch.Elapsed}");
        Assert.False(TestChain.AnyJsonFileContains(_chain.HostData, _chain.BridgeDeviceId), "The Host still stores the removed Bridge");
        await WaitUntilAsync(
            () => !TestChain.AnyJsonFileContains(_chain.BridgeData, _chain.HostDeviceId),
            TimeSpan.FromSeconds(5), "The Bridge still stores the removed target");
    }

    [Fact]
    public async Task T_S4_03_the_bridge_removes_the_target_and_the_host_is_told()
    {
        _chain = new TestChain(relay.RelayUrl);
        await _chain.StartHostAsync();
        await _chain.PairAsync();

        var remove = await ConsoleProcess.RunAsync(
            TestChain.BridgeExecutable, TestChain.StartupTimeout, "remove", _chain.Alias, "--data-dir", _chain.BridgeData);

        Assert.True(remove.ExitCode == 0, "remove failed: " + remove.Output);
        Assert.Matches($"(?m)^REMOVED {_chain.HostDeviceId}$", remove.Output);
        await _chain.Host!.WaitForLineAsync($"^REVOKED {_chain.BridgeDeviceId}$", TestChain.StartupTimeout);
        Assert.False(TestChain.AnyJsonFileContains(_chain.BridgeData, _chain.HostDeviceId), "The Bridge still stores the removed target");
    }

    [Fact]
    public async Task T_S4_03_removing_an_unknown_alias_is_reported()
    {
        _chain = new TestChain(relay.RelayUrl);
        await _chain.InitBridgeAsync();

        var remove = await ConsoleProcess.RunAsync(
            TestChain.BridgeExecutable, TestChain.StartupTimeout, "remove", "nosuch", "--data-dir", _chain.BridgeData);

        Assert.Equal(2, remove.ExitCode);
        Assert.Matches("(?m)^UNKNOWN nosuch$", remove.Output);
    }

    public async ValueTask DisposeAsync()
    {
        if (_chain is not null)
        {
            await _chain.DisposeAsync();
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan limit, string failure)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(stopwatch.Elapsed < limit, failure);
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
    }
}
