using System.Diagnostics;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace Rmb.Integration.Tests;

/// <summary>R4 and N6: the secure session comes back by itself. Contract M2a-C1 §3.2.</summary>
[Collection(RelayCollection.Name)]
public sealed class ReconnectTests(RelayContainer relay) : IAsyncLifetime
{
    private static readonly TimeSpan ReconnectLimit = TimeSpan.FromSeconds(60);

    private TestChain? _chain;
    private IContainer? _ownRelay;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task T_R4_01_after_the_host_restarts_calls_work_again_within_60_seconds_without_user_action()
    {
        _chain = new TestChain(relay.RelayUrl);
        await _chain.StartHostAsync();
        await _chain.PairAsync();
        var client = await _chain.ConnectThroughShimAsync();
        await _chain.ReadHelloUntilItWorksAsync(client, TestChain.StartupTimeout);

        await _chain.StopHostAsync();
        await _chain.StartHostAsync();
        var elapsed = await _chain.ReadHelloUntilItWorksAsync(client, ReconnectLimit);

        Assert.True(elapsed <= ReconnectLimit, $"Took {elapsed}");
    }

    [Fact]
    public async Task T_N6_01_after_the_relay_restarts_calls_fail_clearly_then_work_again_within_60_seconds()
    {
        // A relay of its own with a fixed host port, so the address stays the same across the restart.
        var port = Random.Shared.Next(20000, 30000);
        _ownRelay = new ContainerBuilder(RelayContainer.ImageName)
            .WithEnvironment("RELAY_PUBLIC_HOST", "relay.lan.test")
            .WithPortBinding(port, RelayContainer.ContainerPort)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request.ForPort(RelayContainer.ContainerPort).ForPath("/healthz")))
            .Build();
        var ct = TestContext.Current.CancellationToken;
        await _ownRelay.StartAsync(ct);
        _chain = new TestChain($"ws://{_ownRelay.Hostname}:{port}/v1/ws");
        await _chain.StartHostAsync();
        await _chain.PairAsync();
        var client = await _chain.ConnectThroughShimAsync();
        await _chain.ReadHelloUntilItWorksAsync(client, TestChain.StartupTimeout);

        await _ownRelay.StopAsync(ct);
        var stopwatch = Stopwatch.StartNew();
        var duringOutage = await _chain.ReadHelloExpectingFailureAsync(client);
        stopwatch.Stop();
        Assert.True(stopwatch.Elapsed <= TimeSpan.FromSeconds(5), $"The failing call took {stopwatch.Elapsed}");
        Assert.Contains(_chain.Alias, duringOutage);

        await _ownRelay.StartAsync(ct);
        var elapsed = await _chain.ReadHelloUntilItWorksAsync(client, ReconnectLimit);

        Assert.True(elapsed <= ReconnectLimit, $"Took {elapsed}");
    }

    public async ValueTask DisposeAsync()
    {
        if (_chain is not null)
        {
            await _chain.DisposeAsync();
        }

        if (_ownRelay is not null)
        {
            await _ownRelay.DisposeAsync();
        }
    }
}
