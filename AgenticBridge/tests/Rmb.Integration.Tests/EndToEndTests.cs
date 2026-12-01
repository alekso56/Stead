using System.Diagnostics;
using Rmb.TestSupport;

namespace Rmb.Integration.Tests;

/// <summary>
/// T-E2E-01, T-E2E-02, T-SHIM-01: relay container on the remote Docker host, Host and Bridge
/// processes on this PC, an MCP client speaking stdio to rmb-mcp.exe. Contract M1-C1; pairing with
/// consent and the secure session from M2a-C1.
/// </summary>
[Collection(RelayCollection.Name)]
public sealed class EndToEndTests(RelayContainer relay) : IAsyncLifetime
{
    private static readonly string[] AllowedSuites =
    [
        "TLS_AES_128_GCM_SHA256", "TLS_AES_256_GCM_SHA384", "TLS_CHACHA20_POLY1305_SHA256",
        "TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256", "TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384",
        "TLS_ECDHE_ECDSA_WITH_CHACHA20_POLY1305_SHA256",
    ];

    private TestChain _chain = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _chain = new TestChain(relay.RelayUrl);
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task T_E2E_01_pair_with_consent_list_tools_and_read_a_file_over_the_secure_session()
    {
        await _chain.StartHostAsync();
        await _chain.PairAsync();
        var client = await _chain.ConnectThroughShimAsync();

        var tools = await client.ListToolsAsync(cancellationToken: Ct);
        var result = await _chain.ReadHelloAsync(client, Ct);
        var session = await _chain.Host!.WaitForLineAsync(
            $@"^SESSION OPEN {_chain.BridgeDeviceId} (Tls12|Tls13) (\S+)$", TestChain.StartupTimeout);

        Assert.Contains($"{_chain.Alias}_files_read_file", tools.Select(tool => tool.ProtocolTool.Name));
        Assert.True(result.IsError != true, ToolResults.Text(result));
        Assert.Equal(TestChain.HelloContent, ToolResults.Text(result));
        Assert.Contains(session.Groups[2].Value, AllowedSuites);

        // T-S8-02: nothing on disk holds a private key after a full run.
        _chain.AssertNoPrivateKeyMaterialOnDisk();
    }

    [Fact]
    public async Task T_E2E_02_a_call_to_an_offline_target_fails_within_5_seconds_and_names_it()
    {
        await _chain.StartHostAsync();
        await _chain.PairAsync();
        var client = await _chain.ConnectThroughShimAsync();
        await _chain.ReadHelloUntilItWorksAsync(client, TestChain.StartupTimeout);

        await _chain.StopHostAsync();
        var stopwatch = Stopwatch.StartNew();
        var message = await _chain.ReadHelloExpectingFailureAsync(client);
        stopwatch.Stop();

        Assert.True(stopwatch.Elapsed <= TimeSpan.FromSeconds(5), $"Took {stopwatch.Elapsed}");
        Assert.Contains(_chain.Alias, message);
        Assert.Contains("offline", message, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(await client.ListToolsAsync(cancellationToken: Ct));
    }

    [Fact]
    public async Task T_SHIM_01_the_shim_starts_the_bridge_service_when_it_is_not_running()
    {
        await _chain.InitBridgeAsync();

        var client = await _chain.ConnectThroughShimAsync();
        var tools = await client.ListToolsAsync(cancellationToken: Ct);

        Assert.NotNull(tools);
    }

    public async ValueTask DisposeAsync() => await _chain.DisposeAsync();
}
