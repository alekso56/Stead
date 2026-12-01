using System.Security.Cryptography;

namespace Rmb.Relay;

internal sealed record DeviceIdentity(string DeviceId, string DeviceName, string PublicKey)
{
    public const int IdSize = 16;

    private const int P256SignatureSize = 64;
    private static ReadOnlySpan<byte> AuthPrefix => "rmb-relay-auth-v1:"u8;

    public static DeviceIdentity? Authenticate(string? deviceName, string? publicKey, string? signature, ReadOnlySpan<byte> nonce)
    {
        if (deviceName is null || deviceName.EnumerateRunes().Count() is < 1 or > 64
            || publicKey is null || signature is null)
        {
            return null;
        }

        Span<byte> signed = stackalloc byte[AuthPrefix.Length + nonce.Length];
        AuthPrefix.CopyTo(signed);
        nonce.CopyTo(signed[AuthPrefix.Length..]);

        using var key = ECDsa.Create();
        try
        {
            var publicKeyBytes = Convert.FromBase64String(publicKey);
            var signatureBytes = Convert.FromBase64String(signature);
            if (signatureBytes.Length != P256SignatureSize)
            {
                return null;
            }

            key.ImportSubjectPublicKeyInfo(publicKeyBytes, out var bytesRead);
            if (bytesRead != publicKeyBytes.Length
                || key.ExportParameters(includePrivateParameters: false).Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value
                || !key.VerifyData(signed, signatureBytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            {
                return null;
            }

            var deviceId = Convert.ToHexStringLower(SHA256.HashData(publicKeyBytes).AsSpan(0, IdSize));
            return new DeviceIdentity(deviceId, deviceName, Convert.ToBase64String(publicKeyBytes));
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException)
        {
            return null;
        }
    }
}
