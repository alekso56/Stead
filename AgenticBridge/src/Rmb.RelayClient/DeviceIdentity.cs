using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;

namespace Rmb.RelayClient;

public sealed class DeviceIdentity : IDisposable
{
    private const int NteNotFound = unchecked((int)0x80090011);
    private const int NteBadKeyset = unchecked((int)0x80090016);

    private readonly ECDsa _key;

    private DeviceIdentity(ECDsa key)
    {
        _key = key;
        var publicKey = key.ExportSubjectPublicKeyInfo();
        PublicKey = Convert.ToBase64String(publicKey);
        DeviceId = Convert.ToHexStringLower(SHA256.HashData(publicKey).AsSpan(0, 16));
    }

    public string DeviceId { get; }

    public string PublicKey { get; }

    public static string KeyNameFor(string dataDirectory)
    {
        var fullPath = Path.GetFullPath(dataDirectory).TrimEnd('\\').ToLowerInvariant();
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(fullPath));
        return "RMB-Device-" + Convert.ToHexStringLower(digest.AsSpan(0, 8));
    }

    public static DeviceIdentity LoadOrCreate(string dataDirectory)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Device identities require Windows key storage.");
        }

        var keyName = KeyNameFor(dataDirectory);
        Directory.CreateDirectory(dataDirectory);
        using var key = OpenOrCreateKey(keyName);
        if (key.Algorithm != CngAlgorithm.ECDsaP256 || key.ExportPolicy != CngExportPolicies.None)
        {
            throw new CryptographicException("The device key must be a non-exportable ECDSA P-256 key.");
        }

        var signingKey = new ECDsaCng(key);
        try
        {
            return new DeviceIdentity(signingKey);
        }
        catch
        {
            signingKey.Dispose();
            throw;
        }
    }

    public static void Delete(string dataDirectory)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Device identities require Windows key storage.");
        }

        try
        {
            using var key = CngKey.Open(KeyNameFor(dataDirectory), CngProvider.MicrosoftSoftwareKeyStorageProvider);
            key.Delete();
        }
        catch (CryptographicException exception) when (IsMissingKey(exception))
        {
            // The key has already been removed or was never created.
        }
    }

    public X509Certificate2 CreateCertificate()
    {
        var request = new CertificateRequest("CN=rmb-device", _key, HashAlgorithmName.SHA256);
        var validFrom = DateTimeOffset.UtcNow.AddDays(-1);
        return request.CreateSelfSigned(validFrom, validFrom.AddYears(1));
    }

    internal byte[] SignChallenge(ReadOnlySpan<byte> nonce)
    {
        ReadOnlySpan<byte> prefix = "rmb-relay-auth-v1:"u8;
        Span<byte> challenge = stackalloc byte[prefix.Length + nonce.Length];
        prefix.CopyTo(challenge);
        nonce.CopyTo(challenge[prefix.Length..]);
        return _key.SignData(challenge, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    public void Dispose() => _key.Dispose();

    [SupportedOSPlatform("windows")]
    private static CngKey OpenOrCreateKey(string keyName)
    {
        using var user = WindowsIdentity.GetCurrent();
        var userSid = user.User ?? throw new InvalidOperationException("The current Windows user has no SID.");
        // CNG keys are shared across sessions for the same Windows user.
        using var mutex = new Mutex(initiallyOwned: false, $"{keyName}-{userSid}", new NamedWaitHandleOptions
        {
            CurrentUserOnly = true,
            CurrentSessionOnly = false,
        });

        try
        {
            mutex.WaitOne();
        }
        catch (AbandonedMutexException)
        {
            // The wait granted ownership. Check CNG for a persisted key before creating one.
        }

        try
        {
            var provider = CngProvider.MicrosoftSoftwareKeyStorageProvider;
            try
            {
                return CngKey.Open(keyName, provider);
            }
            catch (CryptographicException exception) when (IsMissingKey(exception))
            {
                var parameters = new CngKeyCreationParameters
                {
                    Provider = provider,
                    ExportPolicy = CngExportPolicies.None,
                    KeyUsage = CngKeyUsages.Signing,
                };
                return CngKey.Create(CngAlgorithm.ECDsaP256, keyName, parameters);
            }
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    private static bool IsMissingKey(CryptographicException exception) => exception.HResult is NteBadKeyset or NteNotFound;
}
