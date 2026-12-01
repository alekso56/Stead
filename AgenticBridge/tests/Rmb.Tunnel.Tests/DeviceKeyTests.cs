using System.Security.Cryptography;
using System.Text;
using Rmb.RelayClient;
using Rmb.Tunnel.Security;

namespace Rmb.Tunnel.Tests;

/// <summary>S8: device keys in Windows key storage, never in plain text. Contract M2a-C1 §1.</summary>
public sealed class DeviceKeyTests : IDisposable
{
    // DER prefixes of an unencrypted PKCS#8 P-256 key and of a SEC1 ECPrivateKey.
    private static readonly byte[] Pkcs8EcPrefix = [0x30, 0x81, 0x87, 0x02, 0x01, 0x00, 0x30, 0x13, 0x06, 0x07, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x02, 0x01];
    private static readonly byte[] Sec1EcPrefix = [0x30, 0x77, 0x02, 0x01, 0x01, 0x04, 0x20];

    private readonly TestIdentities _identities = new();

    [Fact]
    public void T_S8_01_the_private_key_is_in_user_key_storage_and_cannot_be_exported()
    {
        var folder = _identities.NewFolder();
        _identities.Create(folder);

        using var key = CngKey.Open(DeviceIdentity.KeyNameFor(folder), CngProvider.MicrosoftSoftwareKeyStorageProvider);

        Assert.False(key.IsMachineKey);
        Assert.Equal(CngExportPolicies.None, key.ExportPolicy);
        Assert.Throws<CryptographicException>(() => key.Export(CngKeyBlobFormat.EccPrivateBlob));
        Assert.Throws<CryptographicException>(() => key.Export(CngKeyBlobFormat.Pkcs8PrivateBlob));
    }

    [Fact]
    public void T_S8_01_no_file_in_the_data_folder_holds_private_key_material()
    {
        var folder = _identities.NewFolder();
        using (var identity = _identities.Create(folder))
        using (var certificate = identity.CreateCertificate())
        {
            Assert.True(certificate.HasPrivateKey);
        }

        Assert.False(File.Exists(Path.Combine(folder, "identity.pkcs8")));
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            var bytes = File.ReadAllBytes(file);
            Assert.False(bytes.AsSpan().IndexOf(Pkcs8EcPrefix) >= 0, $"{file} holds a PKCS#8 key");
            Assert.False(bytes.AsSpan().IndexOf(Sec1EcPrefix) >= 0, $"{file} holds an EC private key");
            Assert.DoesNotContain("PRIVATE KEY", Encoding.ASCII.GetString(bytes));
        }
    }

    [Fact]
    public void T_S8_02_the_same_key_is_loaded_again_from_the_same_folder()
    {
        var folder = _identities.NewFolder();
        var first = _identities.Create(folder);
        var second = _identities.Create(folder);

        Assert.Equal(first.DeviceId, second.DeviceId);
        Assert.Equal(first.PublicKey, second.PublicKey);
    }

    [Fact]
    public async Task T_S8_02_concurrent_first_loads_end_with_one_key()
    {
        var folder = _identities.NewFolder();

        var loads = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => _identities.Create(folder))));

        Assert.Single(loads.Select(identity => identity.DeviceId).Distinct());
    }

    [Fact]
    public void T_S8_03_delete_removes_the_key_and_a_new_one_is_created_next_time()
    {
        var folder = _identities.NewFolder();
        string firstId;
        using (var first = DeviceIdentity.LoadOrCreate(folder))
        {
            firstId = first.DeviceId;
        }

        DeviceIdentity.Delete(folder);
        Assert.False(CngKey.Exists(DeviceIdentity.KeyNameFor(folder), CngProvider.MicrosoftSoftwareKeyStorageProvider));
        DeviceIdentity.Delete(folder);

        var second = _identities.Create(folder);
        Assert.NotEqual(firstId, second.DeviceId);
    }

    [Fact]
    public void T_S8_04_the_key_name_follows_the_data_folder()
    {
        const string Folder = @"C:\Temp\Some Folder\RMB\";
        var expectedHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(@"c:\temp\some folder\rmb")))[..16];

        Assert.Equal("RMB-Device-" + expectedHash, DeviceIdentity.KeyNameFor(Folder));
        Assert.Equal(DeviceIdentity.KeyNameFor(Folder), DeviceIdentity.KeyNameFor(@"c:\TEMP\Some Folder\RMB"));
    }

    [Fact]
    public void T_S8_05_the_certificate_carries_the_device_key()
    {
        var identity = _identities.Create();

        using var certificate = identity.CreateCertificate();

        Assert.True(certificate.HasPrivateKey);
        Assert.Equal("CN=rmb-device", certificate.Subject);
        Assert.Equal(Convert.FromBase64String(identity.PublicKey), certificate.PublicKey.ExportSubjectPublicKeyInfo());
        Assert.True(certificate.NotBefore <= DateTime.Now.AddHours(-23));
        Assert.True(certificate.NotAfter >= DateTime.Now.AddDays(360));
    }

    public void Dispose() => _identities.Dispose();
}

/// <summary>S2: the 6-digit confirmation number. Contract M2a-C1 §3.5.</summary>
public sealed class ConfirmationNumberTests
{
    [Fact]
    public void T_S2_01_both_sides_get_the_same_six_digits_from_the_formula()
    {
        using var host = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var bridge = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var hostKey = Convert.ToBase64String(host.ExportSubjectPublicKeyInfo());
        var bridgeKey = Convert.ToBase64String(bridge.ExportSubjectPublicKeyInfo());

        var atHost = ConfirmationNumber.Compute(hostKey, bridgeKey);
        var atBridge = ConfirmationNumber.Compute(bridgeKey, hostKey);

        Assert.Matches(@"^\d{6}$", atHost);
        Assert.Equal(atHost, atBridge);
        Assert.Equal(Expected(hostKey, bridgeKey), atHost);
    }

    // Fixed keys (generated once on 2026-11-24), so the result can't depend on a chance collision of random keys
    // (change request from M2a-T2, contract M2a-C2).
    private const string HostKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAER92sYrEcrJp3vdiLcnwBpPWTwed/UY6LAHLKTCSNFFnBqN7gaQbEr+WrMCVGuwGcLSakPpuOxOZw813Nm3vQww==";
    private const string BridgeKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEqNlgQoVqZMi4e0Ua0rYHnGZhqLbd0UsWsBCOolCiCtF8TjeD/RDxDo18cQk4i2woGo4HaxJvrc4b04qoeocLNg==";
    private const string FakeHostKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAElFmqURSSJtMez5tWK9WnTVCzQWeFcchOVjuqjD7Vs5hrI7J1YQcNYbK1P1pa96goroCOPmwAh0BSBJx/3Xn+FA==";
    private const string FakeBridgeKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAESTvmE/Y3SIKUwTOMrPvCrY0AsPVcsv0X/InKwhWLnGfdx12kdJgrlddU0B+adCSfxrf0OSiXlh48DQtYEtVsfQ==";

    [Fact]
    public void T_S2_01_a_relay_that_swaps_keys_causes_different_numbers()
    {
        // A relay in the middle gives each side its own key instead of the real peer's.
        var shownOnHost = ConfirmationNumber.Compute(HostKey, FakeBridgeKey);
        var shownOnBridge = ConfirmationNumber.Compute(BridgeKey, FakeHostKey);

        Assert.Equal("607615", shownOnHost);
        Assert.Equal("426463", shownOnBridge);
        Assert.Equal(Expected(HostKey, FakeBridgeKey), shownOnHost);
        Assert.Equal(Expected(BridgeKey, FakeHostKey), shownOnBridge);
        Assert.NotEqual(shownOnHost, shownOnBridge);
        Assert.Equal("772105", ConfirmationNumber.Compute(HostKey, BridgeKey));
    }

    // Independent implementation of the formula in M2a-C1 §3.5.
    private static string Expected(string publicKeyA, string publicKeyB)
    {
        var a = Convert.FromBase64String(publicKeyA);
        var b = Convert.FromBase64String(publicKeyB);
        var (low, high) = a.AsSpan().SequenceCompareTo(b) <= 0 ? (a, b) : (b, a);
        var digest = SHA256.HashData([.. Encoding.ASCII.GetBytes("rmb-confirm-v1:"), .. low, .. high]);
        var value = System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(digest);
        return (value % 1_000_000).ToString("D6");
    }
}
