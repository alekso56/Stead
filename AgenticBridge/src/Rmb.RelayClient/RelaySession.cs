using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;

namespace Rmb.RelayClient;

public sealed class RelaySession
{
    public const int MaxPayloadBytes = 1024 * 1024;

    private const byte DataVersion = 1;
    private const int DeviceIdBytes = 16;
    private const int HeaderBytes = 1 + DeviceIdBytes;

    private readonly ClientWebSocket _socket = new();
    private readonly SemaphoreSlim _sendGate = new(1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _requests = new();
    private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly byte[] _receiveBuffer = new byte[16 * 1024];
    private readonly CancellationToken _stopping;

    internal RelaySession(CancellationToken stopping)
    {
        _stopping = stopping;
        _socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
        _socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(10);
    }

    internal async Task AuthenticateAsync(Uri url, DeviceIdentity identity, string deviceName, CancellationToken cancellationToken)
    {
        await _socket.ConnectAsync(url, cancellationToken);

        var challenge = await ReceiveControlAsync(cancellationToken);
        if (challenge.GetProperty("type").GetString() != "challenge" || challenge.GetProperty("protocol").GetInt32() != 2)
        {
            throw new IOException("The relay did not issue a protocol 2 challenge.");
        }

        var nonce = challenge.GetProperty("nonce").GetBytesFromBase64();
        if (nonce.Length != 32)
        {
            throw new IOException("The relay challenge nonce has an invalid size.");
        }

        await SendControlAsync(new
        {
            type = "auth",
            publicKey = identity.PublicKey,
            signature = identity.SignChallenge(nonce),
            deviceName,
        }, cancellationToken);

        var reply = await ReceiveControlAsync(cancellationToken);
        if (reply.GetProperty("type").GetString() != "auth.ok" || reply.GetProperty("deviceId").GetString() != identity.DeviceId)
        {
            throw new IOException("The relay did not authenticate the device identity.");
        }
    }

    public async Task<PairingCode> CreatePairingCodeAsync(CancellationToken cancellationToken)
    {
        var requestId = Guid.NewGuid().ToString("N");
        var reply = await RequestAsync(requestId, new { type = "pair.create", requestId }, cancellationToken);
        switch (ReadString(reply, "type"))
        {
            case "pair.code":
                return new PairingCode(ReadString(reply, "code"), reply.GetProperty("expiresAt").GetDateTimeOffset());
            case "pair.refused":
                throw new IOException($"The relay refused to create a pairing code: {ReadString(reply, "reason")}.");
            default:
                throw new IOException("The relay did not return a pairing code.");
        }
    }

    public async Task<PairClaim> ClaimPairingCodeAsync(string code, CancellationToken cancellationToken)
    {
        var requestId = Guid.NewGuid().ToString("N");
        var reply = await RequestAsync(requestId, new { type = "pair.claim", requestId, code }, cancellationToken);
        return reply.GetProperty("type").GetString() switch
        {
            "pair.offer" => new PairClaim(ReadOffer(reply), null),
            "pair.refused" => new PairClaim(null, ReadString(reply, "reason")),
            _ => throw new IOException("The relay returned an unexpected pairing response."),
        };
    }

    public Task ConfirmPairAsync(string peerId, CancellationToken cancellationToken) =>
        SendControlAsync(new { type = "pair.confirm", peer = peerId }, cancellationToken);

    public Task RejectPairAsync(string peerId, CancellationToken cancellationToken) =>
        SendControlAsync(new { type = "pair.reject", peer = peerId }, cancellationToken);

    public Task RevokePairAsync(string peerId, CancellationToken cancellationToken) =>
        SendControlAsync(new { type = "pair.revoke", peer = peerId }, cancellationToken);

    public Task SendDataAsync(string peerId, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
    {
        if (payload.Length > MaxPayloadBytes)
        {
            throw new ArgumentException("Relay payloads cannot exceed 1 MiB.", nameof(payload));
        }

        var peer = Convert.FromHexString(peerId);
        if (peer.Length != DeviceIdBytes)
        {
            throw new ArgumentException("A device ID must encode 16 bytes.", nameof(peerId));
        }

        var frame = new byte[HeaderBytes + payload.Length];
        frame[0] = DataVersion;
        peer.CopyTo(frame, 1);
        payload.CopyTo(frame.AsMemory(HeaderBytes));
        return SendAsync(frame, WebSocketMessageType.Binary, cancellationToken);
    }

    internal async Task ReadEventsAsync(
        Func<RelaySession, RelayEvent, CancellationToken, ValueTask> onEvent, CancellationToken cancellationToken)
    {
        while (true)
        {
            var (kind, bytes) = await ReceiveAsync(cancellationToken);
            RelayEvent? relayEvent;
            if (kind == WebSocketMessageType.Binary)
            {
                if (bytes.Length < HeaderBytes || bytes[0] != DataVersion)
                {
                    throw new IOException("The relay sent an invalid data frame.");
                }

                var peerId = Convert.ToHexStringLower(bytes.AsSpan(1, DeviceIdBytes));
                relayEvent = new RelayEvent.Data(peerId, bytes.AsMemory(HeaderBytes));
            }
            else
            {
                using var document = JsonDocument.Parse(bytes);
                relayEvent = ReadEvent(document.RootElement);
            }

            if (relayEvent is not null)
            {
                await onEvent(this, relayEvent, cancellationToken);
            }
        }
    }

    internal void End()
    {
        _ended.TrySetResult();
        _socket.Dispose();
    }

    private RelayEvent? ReadEvent(JsonElement frame)
    {
        switch (ReadString(frame, "type"))
        {
            case "pair.offer" when !frame.TryGetProperty("requestId", out _):
                return new RelayEvent.PairOffered(ReadOffer(frame));
            case "pair.completed":
                return new RelayEvent.PairCompleted(ReadPeer(frame));
            case "pair.rejected":
                return new RelayEvent.PairRejected(ReadString(frame, "peer"), ReadString(frame, "reason"));
            case "pair.revoked":
                return new RelayEvent.PairRevoked(ReadString(frame, "peer"));
            case "peer.status":
                return new RelayEvent.PeerStatus(ReadString(frame, "peer"), frame.GetProperty("online").GetBoolean());
            case "data.refused":
                return new RelayEvent.DataRefused(ReadString(frame, "peer"), ReadString(frame, "reason"));
            case "pair.code":
            case "pair.offer":
            case "pair.refused":
                if (_requests.TryGetValue(ReadString(frame, "requestId"), out var reply))
                {
                    reply.TrySetResult(frame.Clone());
                }

                return null;
            case "error":
                return new RelayEvent.ControlError(ReadString(frame, "reason"));
            default:
                throw new IOException("The relay sent an unknown control frame.");
        }
    }

    private async Task<JsonElement> RequestAsync<T>(string requestId, T frame, CancellationToken cancellationToken)
    {
        var reply = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_requests.TryAdd(requestId, reply))
        {
            throw new InvalidOperationException("The pairing request ID is already in use.");
        }

        try
        {
            await SendControlAsync(frame, cancellationToken);
            var completed = await Task.WhenAny(reply.Task, _ended.Task).WaitAsync(cancellationToken);
            if (completed == _ended.Task && !reply.Task.IsCompletedSuccessfully)
            {
                throw new IOException("The relay disconnected while a pairing request was pending.");
            }

            return await reply.Task;
        }
        finally
        {
            _requests.TryRemove(requestId, out _);
        }
    }

    private Task SendControlAsync<T>(T frame, CancellationToken cancellationToken) =>
        SendAsync(JsonSerializer.SerializeToUtf8Bytes(frame, JsonSerializerOptions.Web), WebSocketMessageType.Text, cancellationToken);

    private async Task SendAsync(ReadOnlyMemory<byte> frame, WebSocketMessageType kind, CancellationToken cancellationToken)
    {
        await _sendGate.WaitAsync(cancellationToken);
        var send = SendFrameAsync(frame, kind);
        try
        {
            await send.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // A TLS deadline can expire while a frame is in flight. The frame still owns
            // the send gate, and a failed WebSocket send ends the relay connection.
            _ = ObserveCanceledSendAsync(send);
            throw;
        }
    }

    private async Task SendFrameAsync(ReadOnlyMemory<byte> frame, WebSocketMessageType kind)
    {
        try
        {
            if (_ended.Task.IsCompleted)
            {
                throw new IOException("The relay session is offline.");
            }

            // Canceling an individual send would abort the WebSocket for every tunnel.
            await _socket.SendAsync(frame, kind, endOfMessage: true, _stopping);
        }
        catch (Exception exception) when (exception is WebSocketException or ObjectDisposedException)
        {
            _socket.Abort();
            throw new IOException("The relay connection closed while sending.", exception);
        }
        finally
        {
            _sendGate.Release();
        }
    }

    private static async Task ObserveCanceledSendAsync(Task send) =>
        await send.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

    private async Task<JsonElement> ReceiveControlAsync(CancellationToken cancellationToken)
    {
        var (kind, bytes) = await ReceiveAsync(cancellationToken);
        if (kind != WebSocketMessageType.Text)
        {
            throw new IOException("Expected a relay control frame during authentication.");
        }

        using var document = JsonDocument.Parse(bytes);
        return document.RootElement.Clone();
    }

    private async Task<(WebSocketMessageType Kind, byte[] Bytes)> ReceiveAsync(CancellationToken cancellationToken)
    {
        using var frame = new MemoryStream();
        while (true)
        {
            var fragment = await _socket.ReceiveAsync(_receiveBuffer.AsMemory(), cancellationToken);
            if (fragment.MessageType == WebSocketMessageType.Close)
            {
                throw new IOException($"The relay closed the connection ({_socket.CloseStatus}: {_socket.CloseStatusDescription}).");
            }

            if (frame.Length + fragment.Count > HeaderBytes + MaxPayloadBytes)
            {
                throw new IOException("The relay frame exceeds the maximum size.");
            }

            frame.Write(_receiveBuffer, 0, fragment.Count);
            if (fragment.EndOfMessage)
            {
                return (fragment.MessageType, frame.ToArray());
            }
        }
    }

    private static RelayPeer ReadPeer(JsonElement frame) =>
        frame.GetProperty("peer").Deserialize<RelayPeer>(JsonSerializerOptions.Web)
        ?? throw new JsonException("The relay did not specify a paired device.");

    private static PairOffer ReadOffer(JsonElement frame) =>
        new(ReadPeer(frame), frame.GetProperty("expiresAt").GetDateTimeOffset());

    private static string ReadString(JsonElement frame, string property) =>
        frame.GetProperty(property).GetString() ?? throw new JsonException($"The relay did not specify '{property}'.");
}

