using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;

namespace Rmb.Relay;

internal sealed class RelaySocket(WebSocket socket, ILogger logger)
{
    public const int DataHeaderSize = 1 + DeviceIdentity.IdSize;
    public const byte DataVersion = 0x01;

    private const int MaxMessageSize = DataHeaderSize + 1024 * 1024;
    private const int ReceiveBufferSize = 16 * 1024;
    private const int SendQueueCapacity = 64;

    private readonly byte[] _receiveBuffer = new byte[ReceiveBufferSize];
    private readonly Channel<Message> _outgoing = Channel.CreateBounded<Message>(new BoundedChannelOptions(SendQueueCapacity)
    {
        SingleReader = true,
    });

    public bool IsOpen => socket.State == WebSocketState.Open;

    public void SendJson<T>(T frame) =>
        TryQueue(new Message(WebSocketMessageType.Text, JsonSerializer.SerializeToUtf8Bytes(frame, JsonSerializerOptions.Web)));

    public bool TrySendBinary(byte[] frame) => TryQueue(new Message(WebSocketMessageType.Binary, frame));

    public async Task WriteAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var frame in _outgoing.Reader.ReadAllAsync(cancellationToken))
            {
                await socket.SendAsync(frame.Bytes.AsMemory(), frame.Type, endOfMessage: true, cancellationToken);
            }
        }
        catch (WebSocketException exception)
        {
            logger.LogDebug("WebSocket send ended with {WebSocketError}", exception.WebSocketErrorCode);
            socket.Abort();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || socket.State == WebSocketState.Aborted)
        {
            logger.LogDebug("WebSocket send canceled");
        }
        finally
        {
            _outgoing.Writer.TryComplete();
        }
    }

    public async Task<Message> ReadAsync(CancellationToken cancellationToken)
    {
        using var message = new MemoryStream();
        while (true)
        {
            var fragment = await socket.ReceiveAsync(_receiveBuffer.AsMemory(), cancellationToken);
            if (fragment.MessageType == WebSocketMessageType.Close)
            {
                return new Message(WebSocketMessageType.Close, []);
            }

            if (message.Length + fragment.Count > MaxMessageSize)
            {
                return new Message(fragment.MessageType, [], TooLarge: true);
            }

            message.Write(_receiveBuffer, 0, fragment.Count);
            if (fragment.EndOfMessage)
            {
                return new Message(fragment.MessageType, message.ToArray());
            }
        }
    }

    public void CompleteWrites() => _outgoing.Writer.TryComplete();

    public static string? ReadString(JsonElement frame, string name)
    {
        if (frame.ValueKind != JsonValueKind.Object || !frame.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        try
        {
            return value.GetString();
        }
        catch (InvalidOperationException)
        {
            // JSON strings containing unpaired surrogate escapes cannot be decoded.
            return null;
        }
    }

    private bool TryQueue(Message message)
    {
        if (!IsOpen)
        {
            return false;
        }

        if (_outgoing.Writer.TryWrite(message))
        {
            return true;
        }

        logger.LogDebug("WebSocket send queue is unavailable");
        socket.Abort();
        return false;
    }

    public readonly record struct Message(WebSocketMessageType Type, byte[] Bytes, bool TooLarge = false)
    {
        public JsonDocument? ReadJson()
        {
            if (Type != WebSocketMessageType.Text || TooLarge)
            {
                return null;
            }

            try
            {
                return JsonDocument.Parse(Bytes);
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }
}
