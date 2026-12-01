using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Rmb.Install;

namespace Rmb.Install.Tests;

/// <summary>S10: the release key and the signed release manifest. Contract M3c-C1 §1.1, §1.2.</summary>
public sealed class SigningTests : IDisposable
{
    private const string Password = "correct horse battery staple";
    private readonly string _workspace = Directory.CreateTempSubdirectory("rmb-signing-").FullName;

    [Fact]
    public void T_S10_01_a_signed_manifest_verifies_with_the_matching_public_key()
    {
        using var key = NewKey();
        var publicKey = PublicKey(key);

        var file = ReleaseSigning.Sign(Sample(), key);

        Assert.Equal(Sample(), ReleaseSigning.Verify(file, publicKey, "host"));
        var json = JsonNode.Parse(file)!;
        Assert.Equal(SigningKeyFile.KeyId(publicKey), json["keyId"]!.GetValue<string>());
        Assert.Equal(64, Convert.FromBase64String(json["signature"]!.GetValue<string>()).Length);
        var payload = JsonNode.Parse(Convert.FromBase64String(json["payload"]!.GetValue<string>()))!;
        Assert.Equal("host", payload["product"]!.GetValue<string>());
        Assert.Equal("1.0.1", payload["version"]!.GetValue<string>());
        Assert.Equal("RemoteHelp-1.0.1-full.nupkg", payload["file"]!.GetValue<string>());
        Assert.Equal(1234, payload["size"]!.GetValue<long>());
    }

    [Fact]
    public void T_S10_02_a_changed_payload_is_refused()
    {
        using var key = NewKey();
        var json = JsonNode.Parse(ReleaseSigning.Sign(Sample(), key))!;
        var payload = Encoding.UTF8.GetString(Convert.FromBase64String(json["payload"]!.GetValue<string>()));
        json["payload"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(payload.Replace("1.0.1", "9.9.9", StringComparison.Ordinal)));

        AssertRefused("signature", Bytes(json), PublicKey(key), "host");
    }

    [Fact]
    public void T_S10_03_a_manifest_from_another_key_is_refused()
    {
        using var ours = NewKey();
        using var theirs = NewKey();
        var forged = ReleaseSigning.Sign(Sample(), theirs);

        AssertRefused("key", forged, PublicKey(ours), "host");

        // Claiming our key ID doesn't help: the signature is still theirs.
        var json = JsonNode.Parse(forged)!;
        json["keyId"] = SigningKeyFile.KeyId(PublicKey(ours));
        AssertRefused("signature", Bytes(json), PublicKey(ours), "host");
    }

    [Fact]
    public void T_S10_04_unsigned_or_malformed_files_are_refused()
    {
        using var key = NewKey();
        var publicKey = PublicKey(key);
        var good = JsonNode.Parse(ReleaseSigning.Sign(Sample(), key))!;

        AssertRefused("format", "not json"u8.ToArray(), publicKey, "host");
        AssertRefused("format", "{}"u8.ToArray(), publicKey, "host");
        AssertRefused("format", Bytes(new JsonObject { ["payload"] = good["payload"]!.GetValue<string>() }), publicKey, "host");

        var unsigned = good.DeepClone();
        unsigned["signature"] = string.Empty;
        AssertRefused("signature", Bytes(unsigned), publicKey, "host");
    }

    [Fact]
    public void T_S10_05_payload_rules_and_product_are_checked_after_the_signature()
    {
        using var key = NewKey();
        var publicKey = PublicKey(key);

        AssertRefused("product", ReleaseSigning.Sign(Sample(), key), publicKey, "bridge");
        AssertRefused("format", SignRaw(key, Payload(sha256: new string('A', 64))), publicKey, "host");
        AssertRefused("format", SignRaw(key, Payload(file: @"..\RemoteHelp-1.0.1-full.nupkg")), publicKey, "host");
        AssertRefused("format", SignRaw(key, Payload(size: 0)), publicKey, "host");
        AssertRefused("format", SignRaw(key, Payload(notes: new string('x', 501))), publicKey, "host");
        AssertRefused("format", SignRaw(key, Payload(product: "other")), publicKey, "other");
        Assert.Equal("1.0.1", ReleaseSigning.Verify(SignRaw(key, Payload()), publicKey, "host").Version);
    }

    [Fact]
    public void T_S10_06_the_key_file_is_encrypted_with_the_password()
    {
        var path = Path.Combine(_workspace, "release-key.pem");

        var publicKey = SigningKeyFile.Create(path, Password);

        var text = File.ReadAllText(path);
        Assert.StartsWith("-----BEGIN ENCRYPTED PRIVATE KEY-----", text, StringComparison.Ordinal);
        Assert.DoesNotContain("BEGIN PRIVATE KEY", text, StringComparison.Ordinal);
        using (var loaded = SigningKeyFile.Load(path, Password))
        {
            Assert.Equal(publicKey, PublicKey(loaded));
        }

        Assert.ThrowsAny<CryptographicException>(() => SigningKeyFile.Load(path, "wrong password here"));
        Assert.Throws<IOException>(() => SigningKeyFile.Create(path, Password));
        Assert.Throws<ArgumentException>(() => SigningKeyFile.Create(Path.Combine(_workspace, "short.pem"), "short"));
        Assert.False(File.Exists(Path.Combine(_workspace, "short.pem")));

        var id = SigningKeyFile.KeyId(publicKey);
        Assert.Matches("^[0-9a-f]{16}$", id);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Convert.FromBase64String(publicKey)))[..16], id);
    }

    public void Dispose() => Directory.Delete(_workspace, recursive: true);

    internal static ReleaseManifest Sample() =>
        new("host", "1.0.1", "RemoteHelp-1.0.1-full.nupkg", new string('a', 64), 1234, "Fixes the banner.",
            new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));

    internal static ECDsa NewKey() => ECDsa.Create(ECCurve.NamedCurves.nistP256);

    internal static string PublicKey(ECDsa key) => Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());

    private static JsonObject Payload(string product = "host", string file = "RemoteHelp-1.0.1-full.nupkg", string? sha256 = null,
        long size = 1234, string notes = "Fixes the banner.") => new()
    {
        ["product"] = product,
        ["version"] = "1.0.1",
        ["file"] = file,
        ["sha256"] = sha256 ?? new string('a', 64),
        ["size"] = size,
        ["notes"] = notes,
        ["published"] = "2026-11-25T12:00:00Z",
    };

    private static byte[] SignRaw(ECDsa key, JsonObject payload)
    {
        var bytes = Bytes(payload);
        return Bytes(new JsonObject
        {
            ["payload"] = Convert.ToBase64String(bytes),
            ["keyId"] = SigningKeyFile.KeyId(PublicKey(key)),
            ["signature"] = Convert.ToBase64String(key.SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
        });
    }

    private static byte[] Bytes(JsonNode node) => Encoding.UTF8.GetBytes(node.ToJsonString());

    private static void AssertRefused(string reason, byte[] file, string publicKey, string product)
    {
        var refused = Assert.Throws<ReleaseVerificationException>(() => ReleaseSigning.Verify(file, publicKey, product));
        Assert.Equal(reason, refused.Reason);
    }
}
