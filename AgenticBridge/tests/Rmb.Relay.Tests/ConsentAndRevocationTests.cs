using System.Text;
using System.Text.Json.Nodes;

namespace Rmb.Relay.Tests;

/// <summary>S2 (relay part) and S4 (revocation): pending pairs, consent and revocation. Contract M2a-C1 §2.1–§2.2.</summary>
public sealed class ConsentAndRevocationTests : IAsyncLifetime
{
    private readonly RelayHost _relay = new();
    private RawDevice _target = null!;
    private RawDevice _bridge = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _target = await RawDevice.ConnectAsync(_relay, "Target PC", Ct);
        _bridge = await RawDevice.ConnectAsync(_relay, "Anna's laptop", Ct);
    }

    [Fact]
    public async Task T_S2_R1_a_reject_tells_both_devices_and_records_no_pair()
    {
        await ClaimAndReceiveOffersAsync();

        await _target.RejectAsync(_bridge.DeviceId, Ct);
        var atBridge = await _bridge.ReceiveJsonAsync("pair.rejected", Ct);
        var atTarget = await _target.ReceiveJsonAsync("pair.rejected", Ct);

        Assert.Equal(_target.DeviceId, atBridge["peer"]!.GetValue<string>());
        Assert.Equal("denied", atBridge["reason"]!.GetValue<string>());
        Assert.Equal(_bridge.DeviceId, atTarget["peer"]!.GetValue<string>());
        Assert.Equal("denied", atTarget["reason"]!.GetValue<string>());
        await AssertDataRefusedAsync(_bridge, _target, "not_paired");
    }

    [Fact]
    public async Task T_S2_R2_a_pending_pair_expires_3_minutes_after_the_claim()
    {
        await ClaimAndReceiveOffersAsync();

        _relay.Clock.Advance(TimeSpan.FromMinutes(3) + TimeSpan.FromSeconds(1));
        var atBridge = await _bridge.ReceiveJsonAsync("pair.rejected", Ct);
        var atTarget = await _target.ReceiveJsonAsync("pair.rejected", Ct);

        Assert.Equal("expired", atBridge["reason"]!.GetValue<string>());
        Assert.Equal("expired", atTarget["reason"]!.GetValue<string>());

        await _target.ConfirmAsync(_bridge.DeviceId, Ct);
        var error = await _target.ReceiveJsonAsync("error", Ct);
        Assert.Equal("unknown_pair", error["reason"]!.GetValue<string>());
    }

    [Fact]
    public async Task T_S2_R3_no_data_is_forwarded_and_no_presence_sent_before_both_confirm()
    {
        await ClaimAndReceiveOffersAsync();
        await AssertDataRefusedAsync(_bridge, _target, "not_paired");

        await _bridge.ConfirmAsync(_target.DeviceId, Ct);
        await AssertDataRefusedAsync(_bridge, _target, "not_paired");
        await AssertDataRefusedAsync(_target, _bridge, "not_paired");

        var completedEarly = await _target.ReceivesWithinAsync(
            frame => frame.Json?["type"]?.GetValue<string>() is "pair.completed" or "peer.status",
            TimeSpan.FromSeconds(1), Ct);
        Assert.False(completedEarly, "The target got pair.completed or presence before it confirmed");
    }

    [Fact]
    public async Task T_S2_R4_a_claim_while_the_owner_is_offline_is_refused_and_the_code_stays_valid()
    {
        var code = await _target.CreatePairingCodeAsync(Ct);
        var targetKey = _target.KeyExport;
        await _target.DisposeAsync();

        var refused = await _bridge.ClaimAsync(code, Ct);
        Assert.Equal("pair.refused", refused["type"]!.GetValue<string>());
        Assert.Equal("owner_offline", refused["reason"]!.GetValue<string>());

        _target = await ReconnectAsync(targetKey, "Target PC");
        var offer = await _bridge.ClaimAsync(code, Ct);
        Assert.Equal("pair.offer", offer["type"]!.GetValue<string>());
    }

    [Fact]
    public async Task T_S2_R5_confirming_a_device_without_a_pending_pair_is_an_error()
    {
        await _bridge.ConfirmAsync(_target.DeviceId, Ct);
        var error = await _bridge.ReceiveJsonAsync("error", Ct);

        Assert.Equal("unknown_pair", error["reason"]!.GetValue<string>());
    }

    [Fact]
    public async Task T_S2_R6_after_both_confirm_presence_is_sent_and_data_is_forwarded()
    {
        await RawDevice.PairAsync(_target, _bridge, Ct);

        var presence = await _bridge.ReceiveAsync(
            frame => frame.Json?["type"]?.GetValue<string>() == "peer.status"
                && frame.Json["peer"]?.GetValue<string>() == _target.DeviceId
                && frame.Json["online"]?.GetValue<bool>() == true,
            Ct);
        await _bridge.SendDataAsync(_target.DeviceId, [0x02, 0, 0, 0, 1, 42], Ct);
        var data = await _target.ReceiveAsync(frame => frame.Binary is not null, Ct);

        Assert.NotNull(presence);
        Assert.Equal(new byte[] { 0x02, 0, 0, 0, 1, 42 }, data.Binary![17..]);
    }

    [Fact]
    public async Task T_S4_R1_revoking_tells_both_sides_and_stops_forwarding_and_presence()
    {
        await RawDevice.PairAsync(_target, _bridge, Ct);

        await _bridge.RevokeAsync(_target.DeviceId, Ct);
        var atBridge = await _bridge.ReceiveJsonAsync("pair.revoked", Ct);
        var atTarget = await _target.ReceiveJsonAsync("pair.revoked", Ct);

        Assert.Equal(_target.DeviceId, atBridge["peer"]!.GetValue<string>());
        Assert.Equal(_bridge.DeviceId, atTarget["peer"]!.GetValue<string>());
        await AssertDataRefusedAsync(_bridge, _target, "not_paired");
        await AssertDataRefusedAsync(_target, _bridge, "not_paired");

        var bridgeKey = _bridge.KeyExport;
        await _bridge.DisposeAsync();
        _bridge = await ReconnectAsync(bridgeKey, "Anna's laptop");
        var presence = await _target.ReceivesWithinAsync(
            frame => frame.Json?["type"]?.GetValue<string>() == "peer.status"
                && frame.Json["peer"]?.GetValue<string>() == _bridge.DeviceId
                && frame.Json["online"]?.GetValue<bool>() == true,
            TimeSpan.FromSeconds(1), Ct);
        Assert.False(presence, "A revoked peer must not be reported online");
    }

    [Fact]
    public async Task T_S4_R2_the_owner_can_revoke_too()
    {
        await RawDevice.PairAsync(_target, _bridge, Ct);

        await _target.RevokeAsync(_bridge.DeviceId, Ct);
        var atTarget = await _target.ReceiveJsonAsync("pair.revoked", Ct);
        var atBridge = await _bridge.ReceiveJsonAsync("pair.revoked", Ct);

        Assert.Equal(_bridge.DeviceId, atTarget["peer"]!.GetValue<string>());
        Assert.Equal(_target.DeviceId, atBridge["peer"]!.GetValue<string>());
        await AssertDataRefusedAsync(_bridge, _target, "not_paired");
    }

    public async ValueTask DisposeAsync()
    {
        await _bridge.DisposeAsync();
        await _target.DisposeAsync();
        await _relay.DisposeAsync();
    }

    private async Task ClaimAndReceiveOffersAsync()
    {
        var code = await _target.CreatePairingCodeAsync(Ct);
        var offer = await _bridge.ClaimAsync(code, Ct);
        Assert.Equal("pair.offer", offer["type"]!.GetValue<string>());
        await _target.ReceiveJsonAsync("pair.offer", Ct);
    }

    private static async Task AssertDataRefusedAsync(RawDevice sender, RawDevice receiver, string reason)
    {
        await sender.SendDataAsync(receiver.DeviceId, Encoding.ASCII.GetBytes("must not arrive"), Ct);
        var refusal = await sender.ReceiveAsync(
            frame => frame.Json?["type"]?.GetValue<string>() == "data.refused"
                && frame.Json["peer"]?.GetValue<string>() == receiver.DeviceId,
            Ct);
        Assert.Equal(reason, refusal.Json!["reason"]!.GetValue<string>());
        Assert.False(await receiver.ReceivesWithinAsync(frame => frame.Binary is not null, TimeSpan.FromMilliseconds(500), Ct));
    }

    private async Task<RawDevice> ReconnectAsync(byte[] privateKey, string name)
    {
        var key = System.Security.Cryptography.ECDsa.Create();
        key.ImportPkcs8PrivateKey(privateKey, out _);
        var device = await RawDevice.OpenAsync(_relay, name, key, Ct);
        await device.AuthenticateAsync(Ct);
        return device;
    }
}

/// <summary>S11: pairing rate limits and no content in relay storage or logs. Contract M2a-C1 §2.3–§2.4.</summary>
public sealed class RateLimitAndStorageTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task T_S11_02_claims_are_limited_to_20_per_hour_per_source_address()
    {
        await using var relay = new RelayHost();
        await using var bridge = await RawDevice.ConnectAsync(relay, "Guesser", Ct);

        for (var attempt = 1; attempt <= 20; attempt++)
        {
            var reply = await bridge.ClaimAsync("00000000", Ct);
            Assert.True(reply["reason"]!.GetValue<string>() == "unknown", $"claim {attempt}: {reply.ToJsonString()}");
        }

        var limited = await bridge.ClaimAsync("00000000", Ct);
        Assert.Equal("rate_limited", limited["reason"]!.GetValue<string>());

        relay.Clock.Advance(TimeSpan.FromMinutes(61));
        var afterAnHour = await bridge.ClaimAsync("00000000", Ct);
        Assert.Equal("unknown", afterAnHour["reason"]!.GetValue<string>());
    }

    [Fact]
    public async Task T_S11_02_the_claim_limit_comes_from_RELAY_CLAIM_LIMIT_PER_HOUR()
    {
        await using var relay = new RelayHost(settings: new Dictionary<string, string> { ["RELAY_CLAIM_LIMIT_PER_HOUR"] = "3" });
        await using var bridge = await RawDevice.ConnectAsync(relay, "Guesser", Ct);

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            Assert.Equal("unknown", (await bridge.ClaimAsync("00000000", Ct))["reason"]!.GetValue<string>());
        }

        Assert.Equal("rate_limited", (await bridge.ClaimAsync("00000000", Ct))["reason"]!.GetValue<string>());
    }

    [Fact]
    public async Task T_S11_03_code_creation_is_limited_to_10_per_hour_per_device()
    {
        await using var relay = new RelayHost();
        await using var target = await RawDevice.ConnectAsync(relay, "Target PC", Ct);

        for (var attempt = 1; attempt <= 10; attempt++)
        {
            Assert.Equal("pair.code", (await CreateAsync(target, $"r{attempt}"))["type"]!.GetValue<string>());
        }

        var limited = await CreateAsync(target, "r11");
        Assert.Equal("pair.refused", limited["type"]!.GetValue<string>());
        Assert.Equal("rate_limited", limited["reason"]!.GetValue<string>());

        relay.Clock.Advance(TimeSpan.FromMinutes(61));
        Assert.Equal("pair.code", (await CreateAsync(target, "r12"))["type"]!.GetValue<string>());
    }

    [Fact]
    public async Task T_S11_04_relay_storage_and_logs_hold_no_payloads_codes_or_offers()
    {
        const string Marker = "RMB-PAYLOAD-MARKER-7f3a";
        var relay = new RelayHost();
        string code;
        await using (var target = await RawDevice.ConnectAsync(relay, "Target PC", Ct))
        await using (var bridge = await RawDevice.ConnectAsync(relay, "Anna's laptop", Ct))
        {
            code = await target.CreatePairingCodeAsync(Ct);
            Assert.Equal("pair.offer", (await bridge.ClaimAsync(code, Ct))["type"]!.GetValue<string>());
            await target.ReceiveJsonAsync("pair.offer", Ct);
            await target.ConfirmAsync(bridge.DeviceId, Ct);
            await bridge.ConfirmAsync(target.DeviceId, Ct);
            await target.ReceiveJsonAsync("pair.completed", Ct);

            await bridge.SendDataAsync(target.DeviceId, Encoding.UTF8.GetBytes(Marker), Ct);
            await target.ReceiveAsync(frame => frame.Binary is not null, Ct);
            await target.SendDataAsync(bridge.DeviceId, Encoding.UTF8.GetBytes(Marker), Ct);
            await bridge.ReceiveAsync(frame => frame.Binary is not null, Ct);
        }

        try
        {
            Assert.DoesNotContain(relay.LogMessages, line => line.Contains(Marker) || line.Contains(code));
            var files = Directory.EnumerateFiles(relay.DataPath, "*", SearchOption.AllDirectories).ToArray();
            Assert.NotEmpty(files);
            foreach (var file in files)
            {
                // Read while the relay still runs, so SQLite's journal files are included.
                await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var copy = new MemoryStream();
                await stream.CopyToAsync(copy, Ct);
                var bytes = copy.ToArray();
                Assert.False(bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(Marker)) >= 0, $"{file} contains a payload");
                Assert.False(bytes.AsSpan().IndexOf(Encoding.ASCII.GetBytes(code)) >= 0, $"{file} contains the pairing code");
            }
        }
        finally
        {
            await relay.DisposeAsync();
        }
    }

    private static async Task<JsonObject> CreateAsync(RawDevice device, string requestId)
    {
        await device.SendJsonAsync(new JsonObject { ["type"] = "pair.create", ["requestId"] = requestId }, Ct);
        var reply = await device.ReceiveAsync(
            frame => frame.Json?["requestId"]?.GetValue<string>() == requestId
                && frame.Json["type"]?.GetValue<string>() is "pair.code" or "pair.refused",
            Ct);
        return reply.Json!;
    }
}
