using System.Text;
using System.Text.RegularExpressions;

namespace Rmb.Relay.Tests;

/// <summary>R3 and S11 (M1 part): pairing codes on the relay. Contract M1-C1, consent flow from M2a-C1.</summary>
public sealed class PairingTests : IAsyncLifetime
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
    public async Task T_R3_01_a_code_is_8_digits_valid_10_minutes_and_never_stored_in_plain_text()
    {
        await _target.SendJsonAsync(new() { ["type"] = "pair.create", ["requestId"] = "r1" }, Ct);
        var reply = await _target.ReceiveJsonAsync("pair.code", Ct);

        var code = reply["code"]!.GetValue<string>();
        Assert.Matches(new Regex(@"^\d{8}$"), code);
        Assert.Equal("r1", reply["requestId"]!.GetValue<string>());
        var expiresAt = DateTimeOffset.Parse(reply["expiresAt"]!.GetValue<string>());
        Assert.Equal(_relay.Clock.GetUtcNow().AddMinutes(10), expiresAt, TimeSpan.FromSeconds(5));

        foreach (var file in Directory.EnumerateFiles(_relay.DataPath, "*", SearchOption.AllDirectories))
        {
            var bytes = await ReadSharedAsync(file);
            Assert.False(Contains(bytes, Encoding.ASCII.GetBytes(code)), $"{file} contains the code in ASCII");
            Assert.False(Contains(bytes, Encoding.Unicode.GetBytes(code)), $"{file} contains the code in UTF-16");
        }
    }

    [Fact]
    public async Task T_R3_02_claiming_the_right_code_offers_each_device_the_others_key_and_pairs_after_both_confirm()
    {
        var code = await _target.CreatePairingCodeAsync(Ct);

        var offerToBridge = await _bridge.ClaimAsync(code, Ct);
        var offerToTarget = await _target.ReceiveJsonAsync("pair.offer", Ct);

        Assert.Equal("pair.offer", offerToBridge["type"]!.GetValue<string>());
        Assert.Equal(_target.DeviceId, offerToBridge["peer"]!["deviceId"]!.GetValue<string>());
        Assert.Equal("Target PC", offerToBridge["peer"]!["deviceName"]!.GetValue<string>());
        Assert.Equal(_target.PublicKeyBase64, offerToBridge["peer"]!["publicKey"]!.GetValue<string>());
        Assert.Equal(_bridge.DeviceId, offerToTarget["peer"]!["deviceId"]!.GetValue<string>());
        Assert.Equal("Anna's laptop", offerToTarget["peer"]!["deviceName"]!.GetValue<string>());
        Assert.Equal(_bridge.PublicKeyBase64, offerToTarget["peer"]!["publicKey"]!.GetValue<string>());
        var expiresAt = DateTimeOffset.Parse(offerToTarget["expiresAt"]!.GetValue<string>());
        Assert.Equal(_relay.Clock.GetUtcNow().AddMinutes(3), expiresAt, TimeSpan.FromSeconds(5));

        await _target.ConfirmAsync(_bridge.DeviceId, Ct);
        await _bridge.ConfirmAsync(_target.DeviceId, Ct);
        var completedAtTarget = await _target.ReceiveJsonAsync("pair.completed", Ct);
        var completedAtBridge = await _bridge.ReceiveJsonAsync("pair.completed", Ct);

        Assert.Equal(_bridge.DeviceId, completedAtTarget["peer"]!["deviceId"]!.GetValue<string>());
        Assert.Equal(_bridge.PublicKeyBase64, completedAtTarget["peer"]!["publicKey"]!.GetValue<string>());
        Assert.Equal(_target.DeviceId, completedAtBridge["peer"]!["deviceId"]!.GetValue<string>());
        Assert.Equal(_target.PublicKeyBase64, completedAtBridge["peer"]!["publicKey"]!.GetValue<string>());
    }

    [Fact]
    public async Task T_R3_03_a_code_can_be_used_only_once()
    {
        await using var third = await RawDevice.ConnectAsync(_relay, "Someone else", Ct);
        var code = await _target.CreatePairingCodeAsync(Ct);

        var first = await _bridge.ClaimAsync(code, Ct);
        var second = await third.ClaimAsync(code, Ct);

        Assert.Equal("pair.offer", first["type"]!.GetValue<string>());
        AssertRefused(second, "used");
    }

    [Fact]
    public async Task T_R3_04_a_code_expires_after_10_minutes()
    {
        var code = await _target.CreatePairingCodeAsync(Ct);

        _relay.Clock.Advance(TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(1));
        var reply = await _bridge.ClaimAsync(code, Ct);

        AssertRefused(reply, "expired");
    }

    [Fact]
    public async Task T_R3_05_five_wrong_claims_invalidate_an_active_code()
    {
        var code = await _target.CreatePairingCodeAsync(Ct);
        var wrongCodes = Enumerable.Range(1, 5)
            .Select(offset => ((long.Parse(code) + offset) % 100_000_000).ToString("D8"))
            .ToArray();

        foreach (var wrong in wrongCodes)
        {
            AssertRefused(await _bridge.ClaimAsync(wrong, Ct), "unknown");
        }

        var reply = await _bridge.ClaimAsync(code, Ct);

        AssertRefused(reply, "invalidated");
    }

    [Fact]
    public async Task T_R3_unknown_codes_are_refused()
    {
        var reply = await _bridge.ClaimAsync("00000000", Ct);

        AssertRefused(reply, "unknown");
    }

    public async ValueTask DisposeAsync()
    {
        await _bridge.DisposeAsync();
        await _target.DisposeAsync();
        await _relay.DisposeAsync();
    }

    private static void AssertRefused(System.Text.Json.Nodes.JsonObject reply, string reason)
    {
        Assert.Equal("pair.refused", reply["type"]!.GetValue<string>());
        Assert.Equal(reason, reply["reason"]!.GetValue<string>());
    }

    private static async Task<byte[]> ReadSharedAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy, Ct);
        return copy.ToArray();
    }

    private static bool Contains(byte[] haystack, byte[] needle) =>
        haystack.AsSpan().IndexOf(needle) >= 0;
}
