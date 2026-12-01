using System.Security.Cryptography;
using System.Text.Json;

namespace Rmb.Install;

/// <summary>Why an update or manifest was refused (M3c-C1 §1.2).</summary>
public sealed class ReleaseVerificationException(string reason, string message) : Exception(message)
{
    /// <summary>One of format, key, signature, product, version, file, package, source.</summary>
    public string Reason { get; } = reason;
}

/// <summary>The update source could not be reached or answered with an error (M3c-C1 §2.2).</summary>
public sealed class UpdateUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The signed release description (M3c-C1 §1.2).</summary>
public sealed record ReleaseManifest(string Product, string Version, string File, string Sha256, long Size, string Notes, DateTimeOffset Published);

/// <summary>The project's release signing key file (M3c-C1 §1.1).</summary>
public static class SigningKeyFile
{
    private static readonly PbeParameters KeyEncryption =
        new(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 600_000);

    public static string Create(string path, string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        if (password.Length < 12)
        {
            throw new ArgumentException("The password must have at least 12 characters.", nameof(password));
        }

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var encryptedKey = key.ExportEncryptedPkcs8PrivateKeyPem(password, KeyEncryption);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var writer = new StreamWriter(stream);
        writer.WriteLine(encryptedKey);
        return Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
    }

    public static ECDsa Load(string path, string password)
    {
        var pem = File.ReadAllText(path);
        var key = ECDsa.Create();
        try
        {
            key.ImportFromEncryptedPem(pem, password);
            RequireP256(key);
            return key;
        }
        catch (ArgumentException exception)
        {
            key.Dispose();
            throw new CryptographicException("The encrypted release key file is invalid.", exception);
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    public static string KeyId(string publicKey) => KeyId(Convert.FromBase64String(publicKey));

    internal static string KeyId(byte[] publicKey) =>
        Convert.ToHexStringLower(SHA256.HashData(publicKey).AsSpan(0, 8));

    internal static void RequireP256(ECDsa key)
    {
        if (key.ExportParameters(includePrivateParameters: false).Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value)
        {
            throw new CryptographicException("The release key must use ECDSA P-256.");
        }
    }
}

/// <summary>Signs and verifies release-manifest.json (M3c-C1 §1.2).</summary>
public static class ReleaseSigning
{
    private const DSASignatureFormat SignatureFormat = DSASignatureFormat.IeeeP1363FixedFieldConcatenation;

    public static byte[] Sign(ReleaseManifest manifest, ECDsa key)
    {
        Validate(manifest);
        SigningKeyFile.RequireP256(key);
        var payload = JsonSerializer.SerializeToUtf8Bytes(manifest, ReleaseFiles.JsonOptions);
        return JsonSerializer.SerializeToUtf8Bytes(new Envelope(
            Convert.ToBase64String(payload),
            SigningKeyFile.KeyId(key.ExportSubjectPublicKeyInfo()),
            Convert.ToBase64String(key.SignData(payload, HashAlgorithmName.SHA256, SignatureFormat))), ReleaseFiles.JsonOptions);
    }

    public static ReleaseManifest Verify(byte[] file, string publicKey, string product)
    {
        Envelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<Envelope>(file, ReleaseFiles.JsonOptions);
        }
        catch (JsonException)
        {
            throw FormatError();
        }

        if (envelope is not { Payload: not null, KeyId: not null, Signature: not null })
        {
            throw FormatError();
        }

        using var key = OpenPublicKey(publicKey, envelope.KeyId);
        byte[] payload;
        try
        {
            payload = Convert.FromBase64String(envelope.Payload);
        }
        catch (FormatException)
        {
            throw FormatError();
        }

        VerifySignature(key, payload, envelope.Signature);
        var manifest = ReadPayload(payload);
        if (manifest.Product != product)
        {
            throw new ReleaseVerificationException("product", "The manifest is for a different product.");
        }

        return manifest;
    }

    private static ECDsa OpenPublicKey(string publicKey, string keyId)
    {
        var key = ECDsa.Create();
        try
        {
            var bytes = Convert.FromBase64String(publicKey);
            if (keyId != SigningKeyFile.KeyId(bytes))
            {
                throw new CryptographicException("The key ID does not match.");
            }

            key.ImportSubjectPublicKeyInfo(bytes, out var bytesRead);
            if (bytesRead != bytes.Length)
            {
                throw new CryptographicException("The public key contains trailing data.");
            }

            SigningKeyFile.RequireP256(key);
            return key;
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException or ArgumentException)
        {
            key.Dispose();
            throw new ReleaseVerificationException("key", "The manifest key does not match the configured release key.");
        }
    }

    private static void VerifySignature(ECDsa key, byte[] payload, string encodedSignature)
    {
        Span<byte> signature = stackalloc byte[64];
        if (!Convert.TryFromBase64String(encodedSignature, signature, out var length) || length != signature.Length ||
            !key.VerifyData(payload, signature, HashAlgorithmName.SHA256, SignatureFormat))
        {
            throw new ReleaseVerificationException("signature", "The release manifest signature is invalid.");
        }
    }

    private static ReleaseManifest ReadPayload(byte[] payload)
    {
        try
        {
            var manifest = JsonSerializer.Deserialize<ReleaseManifest>(payload, ReleaseFiles.JsonOptions);
            using var document = JsonDocument.Parse(payload);
            if (manifest is null ||
                !document.RootElement.TryGetProperty("published", out var published) ||
                published.GetString() is not { } timestamp ||
                !(timestamp.EndsWith('Z') || timestamp.EndsWith("+00:00", StringComparison.Ordinal)))
            {
                throw FormatError();
            }

            Validate(manifest);
            return manifest;
        }
        catch (JsonException)
        {
            throw FormatError();
        }
    }

    private static void Validate(ReleaseManifest manifest)
    {
        if (manifest.Product is not ("host" or "bridge") ||
            !ReleaseVersion.TryParse(manifest.Version, out _) ||
            !ReleaseFiles.IsPackageFileName(manifest.File) ||
            manifest.Sha256 is not { Length: 64 } ||
            !manifest.Sha256.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') ||
            manifest.Size <= 0 ||
            manifest.Notes is not { Length: <= 500 } ||
            manifest.Published.Offset != TimeSpan.Zero)
        {
            throw FormatError();
        }
    }

    private static ReleaseVerificationException FormatError() => new("format", "The release manifest format is invalid.");

    private sealed record Envelope(string Payload, string KeyId, string Signature);
}
