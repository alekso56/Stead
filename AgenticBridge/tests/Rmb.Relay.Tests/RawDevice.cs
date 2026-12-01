using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace Rmb.Relay.Tests;

/// <summary>A device that speaks the relay protocol I4 directly (09-m1-interface-contracts.md §1).</summary>
public sealed class RawDevice : IAsyncDisposable
{
    public static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(10);

    private readonly WebSocket _socket;
    private readonly Channel<RelayFrame> _incoming = Channel.CreateUnbounded<RelayFrame>();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _receiveLoop;

    private bool _disposed;

    private RawDevice(WebSocket socket, ECDsa key, string name)
    {
        _socket = socket;
        Key = key;
        KeyExport = key.ExportPkcs8PrivateKey();
        Name = name;
        _receiveLoop = ReceiveLoopAsync();
    }

    public ECDsa Key { get; }

    /// <summary>The private key, so a test can reconnect as the same device after disposing this one.</summary>
    public byte[] KeyExport { get; }

    public string Name { get; }

    public string DeviceId { get; private set; } = string.Empty;

    public string PublicKeyBase64 => Convert.ToBase64String(Key.ExportSubjectPublicKeyInfo());

    public WebSocketCloseStatus? CloseStatus => _socket.CloseStatus;

    public string? CloseDescription => _socket.CloseStatusDescription;

    public static string DeviceIdOf(ECDsa key) =>
        Convert.ToHexStringLower(SHA256.HashData(key.ExportSubjectPublicKeyInfo())[..16]);

    /// <summary>Connects and authenticates. Throws if authentication fails.</summary>
    public static async Task<RawDevice> ConnectAsync(
        RelayHost relay, string name, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? headers = null)
    {
        var device = await OpenAsync(relay, name, ECDsa.Create(ECCurve.NamedCurves.nistP256), cancellationToken, headers);
        await device.AuthenticateAsync(cancellationToken);
        return device;
    }

    /// <summary>Answers the challenge with this device's key and waits for auth.ok.</summary>
    public async Task AuthenticateAsync(CancellationToken cancellationToken)
    {
        var challenge = await ReceiveJsonAsync("challenge", cancellationToken);
        await SendAuthAsync(Convert.FromBase64String(challenge["nonce"]!.GetValue<string>()), cancellationToken);
        var ok = await ReceiveJsonAsync("auth.ok", cancellationToken);
        DeviceId = ok["deviceId"]!.GetValue<string>();
    }

    /// <summary>Opens the socket without authenticating, for tests of the authentication rules.</summary>
    public static async Task<RawDevice> OpenAsync(
        RelayHost relay, string name, ECDsa key, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? headers = null)
    {
        var client = relay.Server.CreateWebSocketClient();
        if (headers is not null)
        {
            client.ConfigureRequest = request =>
            {
                foreach (var (header, value) in headers)
                {
                    request.Headers[header] = value;
                }
            };
        }

        var socket = await client.ConnectAsync(relay.WebSocketUri, cancellationToken);
        return new RawDevice(socket, key, name);
    }

    public Task SendAuthAsync(byte[] nonce, CancellationToken cancellationToken, ECDsa? signingKey = null)
    {
        var signed = Encoding.ASCII.GetBytes("rmb-relay-auth-v1:").Concat(nonce).ToArray();
        var signature = (signingKey ?? Key).SignData(signed, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return SendJsonAsync(
            new JsonObject
            {
                ["type"] = "auth",
                ["publicKey"] = PublicKeyBase64,
                ["signature"] = Convert.ToBase64String(signature),
                ["deviceName"] = Name,
            },
            cancellationToken);
    }

    public Task SendJsonAsync(JsonObject frame, CancellationToken cancellationToken) =>
        _socket.SendAsync(Encoding.UTF8.GetBytes(frame.ToJsonString()), WebSocketMessageType.Text, endOfMessage: true, cancellationToken);

    public async Task<string> CreatePairingCodeAsync(CancellationToken cancellationToken)
    {
        await SendJsonAsync(new JsonObject { ["type"] = "pair.create", ["requestId"] = "create-1" }, cancellationToken);
        var reply = await ReceiveJsonAsync("pair.code", cancellationToken);
        return reply["code"]!.GetValue<string>();
    }

    /// <summary>Sends pair.claim and returns the reply (pair.offer or pair.refused). Contract M2a-C1 §2.1.</summary>
    public async Task<JsonObject> ClaimAsync(string code, CancellationToken cancellationToken)
    {
        var requestId = Guid.NewGuid().ToString("N");
        await SendJsonAsync(new JsonObject { ["type"] = "pair.claim", ["requestId"] = requestId, ["code"] = code }, cancellationToken);
        var reply = await ReceiveAsync(
            frame => frame.Json is { } json
                && json["requestId"]?.GetValue<string>() == requestId
                && json["type"]?.GetValue<string>() is "pair.offer" or "pair.refused",
            cancellationToken);
        return reply.Json!;
    }

    public Task ConfirmAsync(string peerDeviceId, CancellationToken cancellationToken) =>
        SendJsonAsync(new JsonObject { ["type"] = "pair.confirm", ["peer"] = peerDeviceId }, cancellationToken);

    public Task RejectAsync(string peerDeviceId, CancellationToken cancellationToken) =>
        SendJsonAsync(new JsonObject { ["type"] = "pair.reject", ["peer"] = peerDeviceId }, cancellationToken);

    public Task RevokeAsync(string peerDeviceId, CancellationToken cancellationToken) =>
        SendJsonAsync(new JsonObject { ["type"] = "pair.revoke", ["peer"] = peerDeviceId }, cancellationToken);

    /// <summary>Full consent flow (M2a-C1 §2.1): code, claim, both offers, both confirmations, both completions.</summary>
    public static async Task PairAsync(RawDevice owner, RawDevice claimer, CancellationToken cancellationToken)
    {
        var code = await owner.CreatePairingCodeAsync(cancellationToken);
        var reply = await claimer.ClaimAsync(code, cancellationToken);
        if (reply["type"]!.GetValue<string>() != "pair.offer")
        {
            throw new InvalidOperationException("Pairing refused: " + reply.ToJsonString());
        }

        await owner.ReceiveJsonAsync("pair.offer", cancellationToken);
        await owner.ConfirmAsync(claimer.DeviceId, cancellationToken);
        await claimer.ConfirmAsync(owner.DeviceId, cancellationToken);
        await owner.ReceiveJsonAsync("pair.completed", cancellationToken);
        await claimer.ReceiveJsonAsync("pair.completed", cancellationToken);
    }

    public Task SendDataAsync(string peerDeviceId, byte[] payload, CancellationToken cancellationToken)
    {
        var frame = new byte[1 + 16 + payload.Length];
        frame[0] = 0x01;
        Convert.FromHexString(peerDeviceId).CopyTo(frame, 1);
        payload.CopyTo(frame, 17);
        return _socket.SendAsync(frame, WebSocketMessageType.Binary, endOfMessage: true, cancellationToken);
    }

    public async Task<JsonObject> ReceiveJsonAsync(string type, CancellationToken cancellationToken) =>
        (await ReceiveAsync(frame => frame.Json?["type"]?.GetValue<string>() == type, cancellationToken)).Json!;

    public async Task<RelayFrame> ReceiveAsync(Func<RelayFrame, bool> match, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout ?? ReplyTimeout);
        while (true)
        {
            var frame = await _incoming.Reader.ReadAsync(deadline.Token);
            if (match(frame))
            {
                return frame;
            }
        }
    }

    /// <summary>True if a matching frame arrives within the window.</summary>
    public async Task<bool> ReceivesWithinAsync(Func<RelayFrame, bool> match, TimeSpan window, CancellationToken cancellationToken)
    {
        try
        {
            await ReceiveAsync(match, cancellationToken, window);
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>Waits until the relay closes the connection.</summary>
    public async Task WaitForCloseAsync(CancellationToken cancellationToken) =>
        await _receiveLoop.WaitAsync(ReplyTimeout, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stop.Cancel();
        if (_socket.State == WebSocketState.Open)
        {
            try
            {
                await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
            }
            catch (WebSocketException)
            {
                // The relay may already have gone.
            }
        }

        try
        {
            await _receiveLoop;
        }
        catch (OperationCanceledException)
        {
        }

        _socket.Dispose();
        Key.Dispose();
        _stop.Dispose();
    }

    private async Task ReceiveLoopAsync()
    {
        var buffer = new byte[2 * 1024 * 1024];
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var received = 0;
                ValueWebSocketReceiveResult result;
                do
                {
                    result = await _socket.ReceiveAsync(buffer.AsMemory(received), _stop.Token);
                    received += result.Count;
                }
                while (!result.EndOfMessage);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }

                var bytes = buffer[..received];
                var frame = result.MessageType == WebSocketMessageType.Text
                    ? new RelayFrame(JsonNode.Parse(bytes)!.AsObject(), null)
                    : new RelayFrame(null, bytes);
                await _incoming.Writer.WriteAsync(frame, _stop.Token);
            }
        }
        catch (Exception exception) when (exception is WebSocketException or OperationCanceledException or JsonException)
        {
            // Connection ended.
        }
        finally
        {
            _incoming.Writer.TryComplete();
        }
    }
}

/// <summary>One frame from the relay: either JSON (text) or binary data.</summary>
public sealed record RelayFrame(JsonObject? Json, byte[]? Binary);
