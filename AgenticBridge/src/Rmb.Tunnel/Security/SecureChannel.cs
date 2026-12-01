using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace Rmb.Tunnel.Security;

/// <summary>Establishes mutual TLS using pinned device keys.</summary>
public static class SecureChannel
{
    private const SslProtocols EnabledProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;

    public static Task<SecureConnection> ConnectAsync(
        Stream transport, X509Certificate2 localCertificate, string pinnedPeerPublicKey, CancellationToken cancellationToken) =>
        AuthenticateAsync(transport, pinnedPeerPublicKey, (stream, token) => stream.AuthenticateAsClientAsync(
            new SslClientAuthenticationOptions
            {
                TargetHost = "rmb-device",
                LocalCertificateSelectionCallback = (_, _, _, _, _) => localCertificate,
                CertificateChainPolicy = PinnedCertificateChainPolicy(),
                EnabledSslProtocols = EnabledProtocols,
                AllowRenegotiation = false,
                AllowTlsResume = false,
            }, token), cancellationToken);

    public static Task<SecureConnection> AcceptAsync(
        Stream transport, X509Certificate2 localCertificate, string pinnedPeerPublicKey, CancellationToken cancellationToken) =>
        AuthenticateAsync(transport, pinnedPeerPublicKey, (stream, token) => stream.AuthenticateAsServerAsync(
            new SslServerAuthenticationOptions
            {
                ServerCertificate = localCertificate,
                ClientCertificateRequired = true,
                CertificateChainPolicy = PinnedCertificateChainPolicy(),
                EnabledSslProtocols = EnabledProtocols,
                AllowRenegotiation = false,
                AllowTlsResume = false,
            }, token), cancellationToken);

    private static async Task<SecureConnection> AuthenticateAsync(
        Stream transport, string pinnedPeerPublicKey, Func<SslStream, CancellationToken, Task> authenticate,
        CancellationToken cancellationToken)
    {
        var pinnedKey = Convert.FromBase64String(pinnedPeerPublicKey);
        var stream = new SslStream(new TlsTransport(transport), leaveInnerStreamOpen: false,
            (_, certificate, _, _) => certificate is X509Certificate2 peer &&
                peer.PublicKey.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(pinnedKey));
        try
        {
            await authenticate(stream, cancellationToken).ConfigureAwait(false);
            if (stream.NegotiatedCipherSuite is not (
                TlsCipherSuite.TLS_AES_128_GCM_SHA256 or
                TlsCipherSuite.TLS_AES_256_GCM_SHA384 or
                TlsCipherSuite.TLS_CHACHA20_POLY1305_SHA256 or
                TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256 or
                TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384 or
                TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_CHACHA20_POLY1305_SHA256))
            {
                throw new AuthenticationException($"The negotiated TLS cipher suite {stream.NegotiatedCipherSuite} is not allowed.");
            }

            return new SecureConnection(stream);
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static X509ChainPolicy PinnedCertificateChainPolicy() => new()
    {
        RevocationMode = X509RevocationMode.NoCheck,
        DisableCertificateDownloads = true,
    };
}
