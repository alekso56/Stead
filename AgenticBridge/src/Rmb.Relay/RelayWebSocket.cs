using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Primitives;

namespace Rmb.Relay;

internal sealed class RelayWebSocket(
    RelayConnections connections, ClientAddressOptions clientAddressOptions, ILogger<RelayWebSocket> logger)
{
    private const WebSocketCloseStatus AuthFailed = (WebSocketCloseStatus)4401;
    private const int NonceSize = 32;

    public async Task HandleAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        using var webSocket = await context.WebSockets.AcceptWebSocketAsync();
        var cancellationToken = context.RequestAborted;
        var headerValues = clientAddressOptions.HeaderName is { } headerName
            ? context.Request.Headers[headerName]
            : StringValues.Empty;
        var sourceAddress = ClientAddress.Resolve(context.Connection.RemoteIpAddress, headerValues, clientAddressOptions);
        var socket = new RelaySocket(webSocket, logger);
        var writer = socket.WriteAsync(cancellationToken);
        var closeStatus = WebSocketCloseStatus.NormalClosure;
        var closeDescription = string.Empty;
        DeviceIdentity? device = null;

        try
        {
            var nonce = RandomNumberGenerator.GetBytes(NonceSize);
            socket.SendJson(new { type = "challenge", protocol = 2, nonce });
            var response = await socket.ReadAsync(cancellationToken);
            if (response.Type == WebSocketMessageType.Close)
            {
                return;
            }

            using (var auth = response.ReadJson())
            {
                if (auth is not null && RelaySocket.ReadString(auth.RootElement, "type") == "auth")
                {
                    device = DeviceIdentity.Authenticate(
                        RelaySocket.ReadString(auth.RootElement, "deviceName"),
                        RelaySocket.ReadString(auth.RootElement, "publicKey"),
                        RelaySocket.ReadString(auth.RootElement, "signature"),
                        nonce);
                }
            }

            if (device is null)
            {
                logger.LogWarning("Authentication refused: {Reason}", "auth_failed");
                closeStatus = AuthFailed;
                closeDescription = "auth_failed";
                return;
            }

            connections.Connect(device, socket);
            while (true)
            {
                var frame = await socket.ReadAsync(cancellationToken);
                if (frame.Type == WebSocketMessageType.Close)
                {
                    return;
                }

                if (frame.TooLarge)
                {
                    logger.LogWarning("Frame refused from device {DeviceId}: {Reason}", device.DeviceId, "message_too_big");
                    closeStatus = WebSocketCloseStatus.MessageTooBig;
                    return;
                }

                Dispatch(device, socket, frame, sourceAddress);
            }
        }
        catch (WebSocketException exception)
        {
            logger.LogDebug("WebSocket receive ended with {WebSocketError}", exception.WebSocketErrorCode);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || webSocket.State == WebSocketState.Aborted)
        {
            logger.LogDebug("WebSocket receive canceled");
        }
        finally
        {
            try
            {
                if (device is not null)
                {
                    connections.Disconnect(device.DeviceId, socket);
                }
            }
            finally
            {
                socket.CompleteWrites();
                await writer;
                if (!cancellationToken.IsCancellationRequested && webSocket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    await CloseAsync(webSocket, closeStatus, closeDescription, cancellationToken);
                }
            }
        }
    }

    private void Dispatch(DeviceIdentity device, RelaySocket socket, RelaySocket.Message frame, string sourceAddress)
    {
        if (frame.Type == WebSocketMessageType.Binary && frame.Bytes.Length >= RelaySocket.DataHeaderSize
            && frame.Bytes[0] == RelaySocket.DataVersion)
        {
            connections.ForwardData(device.DeviceId, socket, frame.Bytes);
            return;
        }

        using var json = frame.ReadJson();
        if (json is not null)
        {
            var root = json.RootElement;
            var requestId = RelaySocket.ReadString(root, "requestId");
            var peerId = ReadPeerId(root);
            switch (RelaySocket.ReadString(root, "type"))
            {
                case "pair.create" when requestId is not null:
                    connections.CreatePairingCode(device.DeviceId, socket, requestId);
                    return;
                case "pair.claim" when requestId is not null:
                    connections.ClaimPairingCode(device, socket, requestId, RelaySocket.ReadString(root, "code"), sourceAddress);
                    return;
                case "pair.confirm" when peerId is not null:
                    connections.ConfirmPair(device.DeviceId, socket, peerId);
                    return;
                case "pair.reject" when peerId is not null:
                    connections.RejectPair(device.DeviceId, socket, peerId);
                    return;
                case "pair.revoke" when peerId is not null:
                    connections.RevokePair(device.DeviceId, peerId);
                    return;
            }
        }

        socket.SendJson(new { type = "error", reason = "unknown_type" });
    }

    private static string? ReadPeerId(JsonElement root)
    {
        var peerId = RelaySocket.ReadString(root, "peer");
        if (peerId is not { Length: DeviceIdentity.IdSize * 2 })
        {
            return null;
        }

        foreach (var digit in peerId)
        {
            if (digit is not (>= '0' and <= '9' or >= 'a' and <= 'f'))
            {
                return null;
            }
        }

        return peerId;
    }

    private async Task CloseAsync(WebSocket socket, WebSocketCloseStatus status, string description, CancellationToken cancellationToken)
    {
        try
        {
            await socket.CloseOutputAsync(status, description, cancellationToken);
        }
        catch (WebSocketException exception)
        {
            logger.LogDebug("WebSocket close ended with {WebSocketError}", exception.WebSocketErrorCode);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogDebug("WebSocket close canceled");
        }
    }
}
