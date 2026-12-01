using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;

namespace Rmb.Relay.Tests;

/// <summary>I4 authentication and data forwarding; S11 (M1 part). Contract M1-C1; pairing through the M2a-C1 consent flow.</summary>
public sealed class ForwardingAndAuthTests : IAsyncLifetime
{
    private const string PayloadMarker = "SECRET-PAYLOAD-MARKER";
    private const WebSocketCloseStatus AuthFailed = (WebSocketCloseStatus)4401;

    private readonly RelayHost _relay = new();
    private RawDevice _target = null!;
    private RawDevice _bridge = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _target = await RawDevice.ConnectAsync(_relay, "Target PC", Ct);
        _bridge = await RawDevice.ConnectAsync(_relay, "Anna's laptop", Ct);
        await RawDevice.PairAsync(_target, _bridge, Ct);

    }

    [Fact]
    public void T_I4_01_device_id_is_derived_from_the_public_key()
    {
        Assert.Equal(RawDevice.DeviceIdOf(_target.Key), _target.DeviceId);
        Assert.Equal(32, _target.DeviceId.Length);
    }

    [Fact]
    public async Task T_I4_01_a_wrong_signature_closes_the_connection_with_auth_failed()
    {
        await using var impostor = await RawDevice.OpenAsync(_relay, "Impostor", ECDsa.Create(ECCurve.NamedCurves.nistP256), Ct);
        var challenge = await impostor.ReceiveJsonAsync("challenge", Ct);
        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        await impostor.SendAuthAsync(Convert.FromBase64String(challenge["nonce"]!.GetValue<string>()), Ct, signingKey: otherKey);
        await impostor.WaitForCloseAsync(Ct);

        Assert.Equal(AuthFailed, impostor.CloseStatus);
        Assert.Equal("auth_failed", impostor.CloseDescription);
    }

    [Fact]
    public async Task T_I4_01_any_frame_before_authentication_closes_the_connection()
    {
        await using var early = await RawDevice.OpenAsync(_relay, "Early", ECDsa.Create(ECCurve.NamedCurves.nistP256), Ct);
        await early.ReceiveJsonAsync("challenge", Ct);

        await early.SendJsonAsync(new() { ["type"] = "pair.create", ["requestId"] = "r1" }, Ct);
        await early.WaitForCloseAsync(Ct);

        Assert.Equal(AuthFailed, early.CloseStatus);
    }

    [Fact]
    public async Task T_I4_02_data_between_paired_devices_is_forwarded_with_the_sender_id()
    {
        var payload = Encoding.ASCII.GetBytes("hello target");

        await _bridge.SendDataAsync(_target.DeviceId, payload, Ct);
        var frame = await _target.ReceiveAsync(f => f.Binary is not null, Ct);

        Assert.Equal(0x01, frame.Binary![0]);
        Assert.Equal(_bridge.DeviceId, Convert.ToHexStringLower(frame.Binary[1..17]));
        Assert.Equal(payload, frame.Binary[17..]);
    }

    [Fact]
    public async Task T_S11_01_data_to_an_unpaired_device_is_refused_and_logged_without_content()
    {
        await using var stranger = await RawDevice.ConnectAsync(_relay, "Stranger", Ct);

        await _bridge.SendDataAsync(stranger.DeviceId, Encoding.ASCII.GetBytes(PayloadMarker), Ct);
        var refusal = await _bridge.ReceiveJsonAsync("data.refused", Ct);
        var strangerGotData = await stranger.ReceivesWithinAsync(f => f.Binary is not null, TimeSpan.FromSeconds(1), Ct);

        Assert.Equal(stranger.DeviceId, refusal["peer"]!.GetValue<string>());
        Assert.Equal("not_paired", refusal["reason"]!.GetValue<string>());
        Assert.False(strangerGotData);
        Assert.Contains(_relay.LogMessages, message => message.Contains("not_paired"));
        Assert.DoesNotContain(_relay.LogMessages, message => message.Contains(PayloadMarker));
    }

    [Fact]
    public async Task T_I4_03_data_to_a_paired_device_that_is_offline_is_refused()
    {
        var targetId = _target.DeviceId;
        await _target.DisposeAsync();
        await _bridge.ReceiveAsync(
            f => f.Json?["type"]?.GetValue<string>() == "peer.status" && f.Json["online"]?.GetValue<bool>() == false,
            Ct);

        await _bridge.SendDataAsync(targetId, Encoding.ASCII.GetBytes("anyone there?"), Ct);
        var refusal = await _bridge.ReceiveJsonAsync("data.refused", Ct);

        Assert.Equal("peer_offline", refusal["reason"]!.GetValue<string>());
        _target = await RawDevice.ConnectAsync(_relay, "Target PC (replacement)", Ct);
    }

    [Fact]
    public async Task T_I4_04_peers_are_told_when_their_partner_connects()
    {
        await _bridge.DisposeAsync();
        _bridge = await ReconnectAsync(_bridge);

        var status = await _target.ReceiveAsync(
            f => f.Json?["type"]?.GetValue<string>() == "peer.status"
                && f.Json["peer"]?.GetValue<string>() == _bridge.DeviceId
                && f.Json["online"]?.GetValue<bool>() == true,
            Ct);

        Assert.NotNull(status);
    }

    [Fact]
    public async Task T_I4_05_unknown_frame_types_get_an_error_and_the_connection_stays_open()
    {
        await _bridge.SendJsonAsync(new() { ["type"] = "no.such.type" }, Ct);
        var error = await _bridge.ReceiveJsonAsync("error", Ct);

        Assert.Equal("unknown_type", error["reason"]!.GetValue<string>());
        var code = await _bridge.CreatePairingCodeAsync(Ct);
        Assert.Equal(8, code.Length);
    }

    public async ValueTask DisposeAsync()
    {
        await _bridge.DisposeAsync();
        await _target.DisposeAsync();
        await _relay.DisposeAsync();
    }

    // Reconnects with the same key, so the relay sees the same device.
    private async Task<RawDevice> ReconnectAsync(RawDevice previous)
    {
        var keyCopy = ECDsa.Create();
        keyCopy.ImportPkcs8PrivateKey(previous.KeyExport, out _);
        var device = await RawDevice.OpenAsync(_relay, previous.Name, keyCopy, Ct);
        await device.AuthenticateAsync(Ct);
        return device;
    }
}
