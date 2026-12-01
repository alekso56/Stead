using System.Text;
using System.Text.Json;
using Rmb.Tunnel.Security;

namespace Rmb.Tunnel.Tests;

/// <summary>FS I5 approval.pending: the approvals message and hello features. Contract M3e-C1 §1.1.</summary>
public sealed class ApprovalsMessageTests : IDisposable
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

    private readonly TestIdentities _identities = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TunnelMessage Parse(string json) => TunnelMessage.Parse(Encoding.UTF8.GetBytes(json));

    [Fact]
    public void T_BADGE_01_hello_features_are_optional_kept_in_order_and_deduplicated()
    {
        var plain = Assert.IsType<TunnelMessage.Hello>(Parse("""{"type":"hello","protocol":2,"deviceName":"Anna's laptop"}"""));
        Assert.Equal("Anna's laptop", plain.DeviceName);
        Assert.Empty(plain.Features);

        var featured = Assert.IsType<TunnelMessage.Hello>(
            Parse("""{"type":"hello","protocol":2,"deviceName":"Anna","features":["approvals","future-thing","approvals"]}"""));
        Assert.Equal(["approvals", "future-thing"], featured.Features);

        var empty = Assert.IsType<TunnelMessage.Hello>(Parse("""{"type":"hello","protocol":2,"deviceName":"Anna","features":[]}"""));
        Assert.Empty(empty.Features);
    }

    [Theory]
    [InlineData("""{"type":"hello","protocol":2,"deviceName":"Anna","features":"approvals"}""")]
    [InlineData("""{"type":"hello","protocol":2,"deviceName":"Anna","features":[1]}""")]
    [InlineData("""{"type":"hello","protocol":2,"deviceName":"Anna","features":[""]}""")]
    [InlineData("""{"type":"hello","protocol":2,"deviceName":"Anna","features":[null]}""")]
    [InlineData("""{"type":"hello","protocol":2,"deviceName":"Anna","features":{"approvals":true}}""")]
    [InlineData("""{"type":"approvals","pending":-1}""")]
    [InlineData("""{"type":"approvals","pending":1001}""")]
    [InlineData("""{"type":"approvals","pending":1.5}""")]
    [InlineData("""{"type":"approvals","pending":"3"}""")]
    [InlineData("""{"type":"approvals"}""")]
    public async Task T_BADGE_02_bad_features_and_counts_break_the_session(string json)
    {
        var (bridge, host) = await ConnectAsync();
        var receiver = new TunnelPeer(host);

        await bridge.SendAsync(Encoding.UTF8.GetBytes(json), Ct);

        var failure = await Assert.ThrowsAsync<IOException>(() => receiver.ReceiveAsync(Ct).WaitAsync(Window, Ct));
        Assert.Equal("Invalid secure tunnel message.", failure.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(1000)]
    public void T_BADGE_03_approvals_carry_a_count_from_0_to_1000(int pending)
    {
        var message = Assert.IsType<TunnelMessage.Approvals>(Parse($$"""{"type":"approvals","pending":{{pending}}}"""));
        Assert.Equal(pending, message.Pending);
    }

    [Fact]
    public async Task T_BADGE_04_peers_send_features_and_counts_and_omit_empty_features()
    {
        var (bridge, host) = await ConnectAsync();
        var bridgePeer = new TunnelPeer(bridge);
        var hostPeer = new TunnelPeer(host);

        await bridgePeer.SendHelloAsync("Anna", [TunnelFeatures.Approvals], Ct);
        var hello = Assert.IsType<TunnelMessage.Hello>(await hostPeer.ReceiveAsync(Ct).WaitAsync(Window, Ct));
        Assert.Equal([TunnelFeatures.Approvals], hello.Features);

        await hostPeer.SendApprovalsAsync(3, Ct);
        var approvals = Assert.IsType<TunnelMessage.Approvals>(await bridgePeer.ReceiveAsync(Ct).WaitAsync(Window, Ct));
        Assert.Equal(3, approvals.Pending);

        await hostPeer.SendHelloAsync("Per's PC", Ct);
        using (var raw = await ReceiveJsonAsync(bridge))
        {
            Assert.Equal("hello", raw.RootElement.GetProperty("type").GetString());
            Assert.False(raw.RootElement.TryGetProperty("features", out _));
        }

        await hostPeer.SendHelloAsync("Per's PC", [], Ct);
        using (var raw = await ReceiveJsonAsync(bridge))
        {
            Assert.False(raw.RootElement.TryGetProperty("features", out _));
        }

        await hostPeer.SendApprovalsAsync(0, Ct);
        using (var raw = await ReceiveJsonAsync(bridge))
        {
            Assert.Equal("approvals", raw.RootElement.GetProperty("type").GetString());
            Assert.Equal(0, raw.RootElement.GetProperty("pending").GetInt32());
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1001)]
    public async Task T_BADGE_04_counts_outside_0_to_1000_are_not_sent(int pending)
    {
        var (_, host) = await ConnectAsync();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => new TunnelPeer(host).SendApprovalsAsync(pending, Ct));
    }

    [Fact]
    public void T_BADGE_05_the_feature_is_called_approvals()
    {
        Assert.Equal("approvals", TunnelFeatures.Approvals);
    }

    public void Dispose() => _identities.Dispose();

    private async Task<(SecureConnection Bridge, SecureConnection Host)> ConnectAsync()
    {
        var bridgeIdentity = _identities.Create();
        var hostIdentity = _identities.Create();
        var bridgeCertificate = bridgeIdentity.CreateCertificate();
        var hostCertificate = hostIdentity.CreateCertificate();
        var relay = new FramedDuplex();
        var accept = SecureChannel.AcceptAsync(relay.B, hostCertificate, bridgeIdentity.PublicKey, Ct);
        var connect = SecureChannel.ConnectAsync(relay.A, bridgeCertificate, hostIdentity.PublicKey, Ct);
        await Task.WhenAll(accept, connect).WaitAsync(Window, Ct);
        return (await connect, await accept);
    }

    private static async Task<JsonDocument> ReceiveJsonAsync(SecureConnection connection)
    {
        var message = await connection.ReceiveAsync(Ct).WaitAsync(Window, Ct);
        Assert.NotNull(message);
        return JsonDocument.Parse(message.Value);
    }
}
