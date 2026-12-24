using System.Text;
using System.Text.Json;
using Rmb.Tunnel.Security;

namespace Rmb.Tunnel.Tests;

/// <summary>Messages over 1 MiB travel in confirmed parts when both peers support it. Contract M3n-C1 §8.</summary>
public sealed class LargeMessageTests : IDisposable
{
    private const string Session = "Invalid secure tunnel message.";
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(20);

    private readonly TestIdentities _identities = new();
    private readonly FramedDuplex _relay = new();
    private TunnelPeer _bridge = null!;
    private TunnelPeer _host = null!;
    private SecureConnection _bridgeConnection = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(1_100_000)]
    [InlineData(5_000_000)]
    [InlineData(36_000_000)]
    public async Task T_LARGE_01_requests_and_answers_arrive_unchanged_in_both_directions(int size)
    {
        await ConnectAsync();
        var (bridgeStream, hostStream) = await OpenAsync(1);
        var receivingHost = ReceiveLoopAsync(_host);
        var receivingBridge = ReceiveLoopAsync(_bridge);
        var text = Text(size);

        // At the same time, so each side confirms the other's parts while sending its own.
        await Task.WhenAll(
            bridgeStream.WriteAsync(Request(7, text), Ct).AsTask(),
            hostStream.WriteAsync(Answer(8, text), Ct).AsTask()).WaitAsync(Window, Ct);

        using var request = JsonDocument.Parse(await ReadLineAsync(hostStream));
        using var answer = JsonDocument.Parse(await ReadLineAsync(bridgeStream));
        Assert.Equal(7, request.RootElement.GetProperty("id").GetInt32());
        Assert.True(request.RootElement.GetProperty("params").GetProperty("data").ValueEquals(text));
        Assert.True(answer.RootElement.GetProperty("result").GetProperty("data").ValueEquals(text));

        _bridge.Disconnect();
        _host.Disconnect();
        await EndAsync(receivingHost, receivingBridge);
    }

    [Fact]
    public async Task T_LARGE_02_a_peer_without_the_feature_gets_an_error_as_before()
    {
        await ConnectAsync(hostFeatures: []);
        var (bridgeStream, hostStream) = await OpenAsync(1);
        await _bridge.SendHelloAsync("Anna", [], Ct);
        Assert.IsType<TunnelMessage.Hello>(await _host.ReceiveAsync(Ct));

        await hostStream.WriteAsync(Answer(8, Text(1_100_000)), Ct);
        var error = Assert.IsType<TunnelMessage.Mcp>(await _bridge.ReceiveAsync(Ct).WaitAsync(Window, Ct));
        Assert.Equal(8, error.Message.GetProperty("id").GetInt32());
        Assert.Equal("The MCP response exceeds the 1 MiB tunnel limit.", error.Message.GetProperty("error").GetProperty("message").GetString());

        await Assert.ThrowsAsync<IOException>(async () =>
            await bridgeStream.WriteAsync(Request(7, Text(1_100_000)), Ct));
    }

    [Fact]
    public async Task T_LARGE_03_the_sender_waits_for_confirmations_and_other_messages_pass()
    {
        await ConnectAsync();
        var (large, largeHost) = await OpenAsync(1, "files");
        var (small, _) = await OpenAsync(2, "terminal");
        var before = Sent();

        var sending = large.WriteAsync(Request(1, Text(6_000_000)), Ct).AsTask();
        await WaitForAsync(() => Sent() - before > 600_000);
        await Task.Delay(300, Ct);

        // Nobody has read anything yet. The relay cuts a PC off when 64 frames wait for it.
        Assert.False(sending.IsCompleted);
        Assert.True(Sent() - before < 800_000, $"{Sent() - before} bytes were sent without a confirmation");
        lock (_relay.FramesFromA)
        {
            Assert.True(_relay.FramesFromA.Count < 64);
        }

        await small.WriteAsync(Line("""{"jsonrpc":"2.0","id":2,"method":"ping"}"""), Ct);
        var confirming = ReceiveLoopAsync(_bridge);
        var first = Assert.IsType<TunnelMessage.Mcp>(await _host.ReceiveAsync(Ct).WaitAsync(Window, Ct));
        Assert.Equal(2, first.StreamId);
        var second = Assert.IsType<TunnelMessage.Mcp>(await _host.ReceiveAsync(Ct).WaitAsync(Window, Ct));
        Assert.Equal(1, second.StreamId);
        await sending.WaitAsync(Window, Ct);
        _ = largeHost;

        _bridge.Disconnect();
        _host.Disconnect();
        await EndAsync(confirming);
    }

    [Theory]
    [InlineData("""{"type":"part","stream":1,"index":1,"last":false,"data":"e30="}""")]
    [InlineData("""{"type":"part","stream":1,"index":0,"last":false,"data":""}""")]
    [InlineData("""{"type":"part","stream":1,"index":0,"last":false,"data":"%%%"}""")]
    [InlineData("""{"type":"part","stream":1,"index":-1,"last":true,"data":"e30="}""")]
    [InlineData("""{"type":"part","stream":1,"index":0,"data":"e30="}""")]
    [InlineData("""{"type":"part","stream":1,"index":0,"last":true,"data":"W10="}""")]
    [InlineData("""{"type":"part","stream":1,"index":0,"last":true,"data":"bm90IGpzb24="}""")]
    [InlineData("""{"type":"part-received"}""")]
    public async Task T_LARGE_04_a_wrong_part_ends_the_session(string json)
    {
        await ConnectAsync();
        await _bridgeConnection.SendAsync(Encoding.UTF8.GetBytes(json), Ct);

        var failure = await Assert.ThrowsAsync<IOException>(() => _host.ReceiveAsync(Ct).WaitAsync(Window, Ct));

        Assert.Equal(Session, failure.Message);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    public async Task T_LARGE_05_parts_must_follow_each_other_on_one_stream(int stream, int index)
    {
        await ConnectAsync();
        await SendPartAsync(1, 0, last: false, 10);
        await SendPartAsync(stream, index, last: false, 10);

        Assert.Equal(Session, (await Assert.ThrowsAsync<IOException>(() => _host.ReceiveAsync(Ct).WaitAsync(Window, Ct))).Message);
    }

    [Fact]
    public async Task T_LARGE_06_a_peer_cannot_fill_the_memory_or_use_parts_unasked()
    {
        await ConnectAsync();
        await SendPartAsync(1, 0, last: false, 256 * 1024 + 1);
        Assert.Equal(Session, (await Assert.ThrowsAsync<IOException>(() => _host.ReceiveAsync(Ct).WaitAsync(Window, Ct))).Message);

        await ConnectAsync();
        var receiving = _host.ReceiveAsync(Ct);
        var parts = 0;
        try
        {
            for (; parts <= 48 * 4 && !receiving.IsCompleted; parts++)
            {
                await SendPartAsync(1, parts, last: false, 256 * 1024);
            }
        }
        catch (IOException)
        {
            // The Host already ended the session.
        }

        Assert.Equal(Session, (await Assert.ThrowsAsync<IOException>(() => receiving.WaitAsync(Window, Ct))).Message);
        Assert.True(parts >= 48 * 4, $"refused after {parts} parts");

        await ConnectAsync(hostFeatures: []);
        await SendPartAsync(1, 0, last: true, 2);
        Assert.Equal(Session, (await Assert.ThrowsAsync<IOException>(() => _host.ReceiveAsync(Ct).WaitAsync(Window, Ct))).Message);
    }

    [Fact]
    public async Task T_LARGE_07_a_cancelled_message_never_arrives_and_the_next_one_does()
    {
        await ConnectAsync();
        var (stream, _) = await OpenAsync(1);
        var before = Sent();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var cancelled = stream.WriteAsync(Request(1, Text(6_000_000)), cancel.Token).AsTask();
        await WaitForAsync(() => Sent() - before > 600_000);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);

        var confirming = ReceiveLoopAsync(_bridge);
        var next = stream.WriteAsync(Request(2, Text(3_000_000)), Ct).AsTask();
        var received = Assert.IsType<TunnelMessage.Mcp>(await _host.ReceiveAsync(Ct).WaitAsync(Window, Ct));

        Assert.Equal(2, received.Message.GetProperty("id").GetInt32());
        await next.WaitAsync(Window, Ct);
        _bridge.Disconnect();
        _host.Disconnect();
        await EndAsync(confirming);
    }

    [Fact]
    public async Task T_LARGE_08_losing_the_connection_ends_a_waiting_sender()
    {
        Assert.Equal("large-messages", TunnelFeatures.LargeMessages);
        Assert.Equal("images", TunnelFeatures.Images);
        await ConnectAsync();
        var (stream, _) = await OpenAsync(1);
        var before = Sent();
        var sending = stream.WriteAsync(Request(1, Text(6_000_000)), Ct).AsTask();
        await WaitForAsync(() => Sent() - before > 600_000);

        _bridge.Disconnect();

        await Assert.ThrowsAsync<IOException>(() => sending.WaitAsync(Window, Ct));
    }

    public void Dispose() => _identities.Dispose();

    // Connected peers that have exchanged hellos.
    private async Task ConnectAsync(string[]? hostFeatures = null)
    {
        var relay = _bridge is null ? _relay : new FramedDuplex();
        var bridgeIdentity = _identities.Create();
        var hostIdentity = _identities.Create();
        var accept = SecureChannel.AcceptAsync(relay.B, hostIdentity.CreateCertificate(), bridgeIdentity.PublicKey, Ct);
        var connect = SecureChannel.ConnectAsync(relay.A, bridgeIdentity.CreateCertificate(), hostIdentity.PublicKey, Ct);
        await Task.WhenAll(accept, connect).WaitAsync(Window, Ct);
        _bridgeConnection = await connect;
        _bridge = new TunnelPeer(_bridgeConnection);
        _host = new TunnelPeer(await accept);
        await _bridge.SendHelloAsync("Anna", [TunnelFeatures.LargeMessages], Ct);
        await _host.SendHelloAsync("Per's PC", hostFeatures ?? [TunnelFeatures.LargeMessages], Ct);
        Assert.IsType<TunnelMessage.Hello>(await _host.ReceiveAsync(Ct));
        Assert.IsType<TunnelMessage.Hello>(await _bridge.ReceiveAsync(Ct));
    }

    private async Task<(TunnelStream Bridge, TunnelStream Host)> OpenAsync(int id, string server = "files")
    {
        var bridgeStream = await _bridge.OpenAsync(id, server, Ct);
        Assert.IsType<TunnelMessage.Open>(await _host.ReceiveAsync(Ct));
        Assert.True(_host.TryAcceptStream(id, server, out var hostStream));
        return (bridgeStream, hostStream);
    }

    private Task SendPartAsync(int stream, int index, bool last, int bytes) => _bridgeConnection.SendAsync(
        JsonSerializer.SerializeToUtf8Bytes(new { type = "part", stream, index, last, data = Convert.ToBase64String(new byte[bytes]) }), Ct);

    private static async Task ReceiveLoopAsync(TunnelPeer peer)
    {
        while (await peer.ReceiveAsync(Ct) is { } message)
        {
            if (message is TunnelMessage.Mcp mcp)
            {
                await peer.ReceiveMcpAsync(mcp, Ct);
            }
        }
    }

    // The loops only end with the connection; the test is over, so their outcome doesn't matter.
    private async Task EndAsync(params Task[] loops)
    {
        await _bridgeConnection.DisposeAsync();
        await Task.WhenAny(Task.WhenAll(loops), Task.Delay(1000, Ct));
    }

    private long Sent()
    {
        lock (_relay.FramesFromA)
        {
            return _relay.FramesFromA.Sum(frame => (long)frame.Length);
        }
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Window;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "the parts were never sent");
            await Task.Delay(20, Ct);
        }
    }

    // Quotes and letters beyond ASCII, so splitting inside a character would show.
    private static string Text(int size)
    {
        const string pattern = "abc+/=æøå 1234567890 €";
        return string.Concat(Enumerable.Repeat(pattern, size / pattern.Length + 1))[..size];
    }

    private static ReadOnlyMemory<byte> Request(int id, string data) =>
        Line("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"tools/call\",\"params\":{\"data\":\"" + data + "\"}}");

    private static ReadOnlyMemory<byte> Answer(int id, string data) =>
        Line("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"result\":{\"data\":\"" + data + "\"}}");

    private static ReadOnlyMemory<byte> Line(string json) => Encoding.UTF8.GetBytes(json + "\n");

    private static async Task<byte[]> ReadLineAsync(TunnelStream stream)
    {
        using var line = new MemoryStream();
        var buffer = new byte[1024 * 1024];
        while (true)
        {
            var count = await stream.ReadAsync(buffer, Ct).AsTask().WaitAsync(Window, Ct);
            Assert.True(count > 0, "the stream ended");
            line.Write(buffer, 0, count);
            if (buffer[count - 1] == (byte)'\n')
            {
                return line.ToArray();
            }
        }
    }
}
