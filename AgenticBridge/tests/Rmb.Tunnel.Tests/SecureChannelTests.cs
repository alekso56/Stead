using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Rmb.RelayClient;
using Rmb.Tunnel.Security;

namespace Rmb.Tunnel.Tests;

/// <summary>S1: TLS with pinned device keys over relay-like frames. Contract M2a-C1 §3.</summary>
public sealed class SecureChannelTests : IDisposable
{
    private const string Secret = "RMB-PLAINTEXT-MARKER-c41d";
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

    private static readonly TlsCipherSuite[] AllowedSuites =
    [
        TlsCipherSuite.TLS_AES_128_GCM_SHA256,
        TlsCipherSuite.TLS_AES_256_GCM_SHA384,
        TlsCipherSuite.TLS_CHACHA20_POLY1305_SHA256,
        TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256,
        TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384,
        TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_CHACHA20_POLY1305_SHA256,
    ];

    private readonly TestIdentities _identities = new();
    private readonly DeviceIdentity _bridge;
    private readonly DeviceIdentity _host;
    private readonly X509Certificate2 _bridgeCertificate;
    private readonly X509Certificate2 _hostCertificate;

    public SecureChannelTests()
    {
        _bridge = _identities.Create();
        _host = _identities.Create();
        _bridgeCertificate = _bridge.CreateCertificate();
        _hostCertificate = _host.CreateCertificate();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task T_S1_01_the_relay_sees_only_ciphertext_and_an_allowed_suite_is_negotiated()
    {
        var relay = new FramedDuplex();
        var (bridge, host) = await HandshakeAsync(relay);

        await bridge.SendAsync(Encoding.UTF8.GetBytes(Secret + " to host"), Ct);
        await host.SendAsync(Encoding.UTF8.GetBytes(Secret + " to bridge"), Ct);
        var atHost = await ReceiveTextAsync(host);
        var atBridge = await ReceiveTextAsync(bridge);

        Assert.Equal(Secret + " to host", atHost);
        Assert.Equal(Secret + " to bridge", atBridge);
        Assert.Contains(bridge.CipherSuite, AllowedSuites);
        Assert.Equal(bridge.CipherSuite, host.CipherSuite);
        Assert.True(bridge.Protocol is SslProtocols.Tls12 or SslProtocols.Tls13, $"Negotiated {bridge.Protocol}");
        var marker = Encoding.UTF8.GetBytes(Secret);
        Assert.False(Concatenate(relay.FramesFromA).AsSpan().IndexOf(marker) >= 0, "Plaintext seen from the Bridge side");
        Assert.False(Concatenate(relay.FramesFromB).AsSpan().IndexOf(marker) >= 0, "Plaintext seen from the Host side");

        await bridge.DisposeAsync();
        await host.DisposeAsync();
    }

    [Fact]
    public async Task T_S1_02_a_changed_frame_is_detected_and_the_session_ends()
    {
        var relay = new FramedDuplex();
        var (bridge, host) = await HandshakeAsync(relay);
        relay.FilterFromA = frame =>
        {
            var changed = frame.ToArray();
            changed[^1] ^= 0x01;
            return [changed];
        };

        await bridge.SendAsync(Encoding.UTF8.GetBytes(Secret), Ct);

        await AssertSessionBrokenAsync(host);
        await bridge.DisposeAsync();
        await host.DisposeAsync();
    }

    [Fact]
    public async Task T_S1_03_a_replayed_frame_is_detected_and_the_session_ends()
    {
        var relay = new FramedDuplex();
        var (bridge, host) = await HandshakeAsync(relay);
        relay.FilterFromA = frame => [frame, frame];

        await bridge.SendAsync(Encoding.UTF8.GetBytes("first"), Ct);
        await bridge.SendAsync(Encoding.UTF8.GetBytes("second"), Ct);

        // The first copy may be accepted; the repeated record must break the session before "second" arrives intact.
        var received = new List<string>();
        var broken = false;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            deadline.CancelAfter(Window);
            while (await host.ReceiveAsync(deadline.Token) is { } message)
            {
                received.Add(Encoding.UTF8.GetString(message.Span));
            }
        }
        catch (Exception exception) when (exception is IOException or AuthenticationException)
        {
            broken = true;
        }

        Assert.True(broken, "A replayed record must end the session with an error. Received: " + string.Join(", ", received));
        Assert.Equal(received.Distinct().Count(), received.Count);
        await bridge.DisposeAsync();
        await host.DisposeAsync();
    }

    [Fact]
    public async Task T_S1_04_an_injected_frame_is_detected_and_the_session_ends()
    {
        var relay = new FramedDuplex();
        var (bridge, host) = await HandshakeAsync(relay);
        var forged = new byte[5 + 48];
        forged[0] = 0x17; // TLS application_data
        forged[1] = 0x03;
        forged[2] = 0x03;
        forged[3] = 0x00;
        forged[4] = 48;
        RandomNumberGenerator.Fill(forged.AsSpan(5));
        var injected = false;
        relay.FilterFromA = frame =>
        {
            if (injected)
            {
                return [frame];
            }

            injected = true;
            return [forged, frame];
        };

        await bridge.SendAsync(Encoding.UTF8.GetBytes(Secret), Ct);

        await AssertSessionBrokenAsync(host);
        await bridge.DisposeAsync();
        await host.DisposeAsync();
    }

    [Fact]
    public async Task T_S1_05_the_host_refuses_a_bridge_whose_key_is_not_pinned()
    {
        var relay = new FramedDuplex();
        using var stranger = _identities.Create();

        var accept = SecureChannel.AcceptAsync(relay.B, _hostCertificate, stranger.PublicKey, Ct);
        var connect = SecureChannel.ConnectAsync(relay.A, _bridgeCertificate, _host.PublicKey, Ct);

        await Assert.ThrowsAsync<AuthenticationException>(() => accept.WaitAsync(Window, Ct));
        await relay.B.DisposeAsync();
        await AssertFailsAsync(connect);
    }

    [Fact]
    public async Task T_S1_05_the_bridge_refuses_a_host_whose_key_is_not_pinned()
    {
        var relay = new FramedDuplex();
        using var stranger = _identities.Create();

        var accept = SecureChannel.AcceptAsync(relay.B, _hostCertificate, _bridge.PublicKey, Ct);
        var connect = SecureChannel.ConnectAsync(relay.A, _bridgeCertificate, stranger.PublicKey, Ct);

        await Assert.ThrowsAsync<AuthenticationException>(() => connect.WaitAsync(Window, Ct));
        await relay.A.DisposeAsync();
        await AssertFailsAsync(accept);
    }

    [Fact]
    public async Task T_S1_06_messages_keep_their_boundaries_and_a_clean_close_reads_as_null()
    {
        var relay = new FramedDuplex();
        var (bridge, host) = await HandshakeAsync(relay);
        var large = new byte[300_000];
        RandomNumberGenerator.Fill(large);

        await bridge.SendAsync(Encoding.UTF8.GetBytes("one"), Ct);
        await bridge.SendAsync(large, Ct);
        await bridge.SendAsync(Encoding.UTF8.GetBytes("three"), Ct);

        Assert.Equal("one", await ReceiveTextAsync(host));
        Assert.Equal(large, (await host.ReceiveAsync(Ct))!.Value.ToArray());
        Assert.Equal("three", await ReceiveTextAsync(host));

        await bridge.DisposeAsync();
        var afterClose = await host.ReceiveAsync(Ct).WaitAsync(Window, Ct);
        Assert.Null(afterClose);
        await host.DisposeAsync();
    }

    [Fact]
    public async Task T_S1_06_a_message_over_1_MiB_is_refused_before_sending()
    {
        var relay = new FramedDuplex();
        var (bridge, host) = await HandshakeAsync(relay);

        await Assert.ThrowsAsync<ArgumentException>(() => bridge.SendAsync(new byte[1024 * 1024 + 1], Ct));

        await bridge.SendAsync(Encoding.UTF8.GetBytes("still open"), Ct);
        Assert.Equal("still open", await ReceiveTextAsync(host));
        await bridge.DisposeAsync();
        await host.DisposeAsync();
    }

    public void Dispose()
    {
        _bridgeCertificate.Dispose();
        _hostCertificate.Dispose();
        _identities.Dispose();
    }

    private async Task<(SecureConnection Bridge, SecureConnection Host)> HandshakeAsync(FramedDuplex relay)
    {
        var accept = SecureChannel.AcceptAsync(relay.B, _hostCertificate, _bridge.PublicKey, Ct);
        var connect = SecureChannel.ConnectAsync(relay.A, _bridgeCertificate, _host.PublicKey, Ct);
        await Task.WhenAll(accept, connect).WaitAsync(Window, Ct);
        return (await connect, await accept);
    }

    private static async Task<string> ReceiveTextAsync(SecureConnection connection)
    {
        var message = await connection.ReceiveAsync(Ct).WaitAsync(Window, Ct);
        Assert.NotNull(message);
        return Encoding.UTF8.GetString(message.Value.Span);
    }

    private static async Task AssertSessionBrokenAsync(SecureConnection receiver)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(Window);
        var exception = await Record.ExceptionAsync(async () =>
        {
            var message = await receiver.ReceiveAsync(deadline.Token);
            Assert.Fail("A corrupted stream delivered a message: " + (message is null ? "<close>" : Encoding.UTF8.GetString(message.Value.Span)));
        });

        Assert.True(exception is IOException or AuthenticationException, $"Expected IOException or AuthenticationException, got {exception}");
    }

    // .NET checks the peer certificate after the TLS exchange itself, so the other side may finish its
    // handshake before the rejection reaches it (change request from M2a-T2, contract M2a-C2). It must
    // then see the failure on its first read: an error or the end of the stream, never a message.
    private static async Task AssertFailsAsync(Task<SecureConnection> attempt)
    {
        var exception = await Record.ExceptionAsync(() => attempt.WaitAsync(Window, Ct));
        if (exception is null)
        {
            await using var connection = await attempt;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            deadline.CancelAfter(Window);
            exception = await Record.ExceptionAsync(async () =>
            {
                var message = await connection.ReceiveAsync(deadline.Token);
                Assert.Null(message);
            });
            Assert.True(exception is null or IOException or AuthenticationException, $"Expected the first read to fail or end, got {exception}");
            return;
        }

        Assert.True(exception is IOException or AuthenticationException, $"Expected the handshake to fail, got {exception}");
    }

    private static byte[] Concatenate(List<byte[]> frames)
    {
        lock (frames)
        {
            return frames.SelectMany(frame => frame).ToArray();
        }
    }
}
