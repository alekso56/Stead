using System.Text.Json;

namespace Rmb.Tunnel;

/// <summary>
/// Carries an MCP message over 1 MiB in parts (M3n-C1 §8). The relay cuts off a peer when too many frames wait for it,
/// so the receiver confirms each part and only a few are ever on their way.
/// </summary>
public sealed partial class TunnelPeer
{
    private const int PartBytes = 256 * 1024;
    private const int MaxUnconfirmedParts = 2;

    // A 25 MB image in base64, with room for the rest of its message.
    private const int MaxLargeMessageBytes = 48 * 1024 * 1024;

    private readonly CancellationTokenSource _offline = new();
    private readonly SemaphoreSlim _largeSend = new(1);
    private readonly SemaphoreSlim _confirmed = new(MaxUnconfirmedParts);
    private volatile bool _takesParts;
    private volatile bool _peerTakesParts;
    private int _unconfirmed;
    private (int StreamId, int Parts, MemoryStream Bytes)? _joining;

    /// <summary>Joins parts; any other message is returned as it is. Called only by the receiving loop.</summary>
    private (TunnelMessage? Message, bool Confirm) TakePart(TunnelMessage message)
    {
        switch (message)
        {
            case TunnelMessage.Hello hello:
                _peerTakesParts = hello.Features.Contains(TunnelFeatures.LargeMessages, StringComparer.Ordinal);
                return (hello, false);
            case TunnelMessage.Part part:
                return (Join(part), true);
            case TunnelMessage.PartReceived:
                if (Interlocked.Decrement(ref _unconfirmed) < 0)
                {
                    throw new FormatException("The peer confirmed a part that was not sent.");
                }

                _confirmed.Release();
                return (null, false);
            default:
                return (message, false);
        }
    }

    private TunnelMessage.Mcp? Join(TunnelMessage.Part part)
    {
        if (!_takesParts || part.Data.Length is 0 or > PartBytes)
        {
            throw new FormatException("Unexpected message part.");
        }

        if (part.Index == 0)
        {
            // A sender that gave up on a message starts the next one here.
            _joining = (part.StreamId, 0, new MemoryStream());
        }

        if (_joining is not { } joining || joining.StreamId != part.StreamId || joining.Parts != part.Index
            || joining.Bytes.Length + part.Data.Length > MaxLargeMessageBytes)
        {
            throw new FormatException("The message parts do not fit together.");
        }

        joining.Bytes.Write(part.Data);
        if (!part.Last)
        {
            _joining = joining with { Parts = joining.Parts + 1 };
            return null;
        }

        _joining = null;
        return TunnelMessage.ParseMcp(part.StreamId, joining.Bytes.GetBuffer().AsMemory(0, (int)joining.Bytes.Length));
    }

    /// <summary>False when the peer doesn't take parts or the message is too large even for them.</summary>
    private async Task<bool> TrySendPartsAsync(int streamId, JsonElement message, CancellationToken cancellationToken)
    {
        if (!_peerTakesParts)
        {
            return false;
        }

        var bytes = JsonSerializer.SerializeToUtf8Bytes(message, WireJson);
        if (bytes.Length > MaxLargeMessageBytes)
        {
            return false;
        }

        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _offline.Token);
        try
        {
            // One at a time: the receiver joins one message, and small messages still pass between the parts.
            await _largeSend.WaitAsync(waiting.Token);
            try
            {
                for (var (index, offset) = (0, 0); offset < bytes.Length; index++, offset += PartBytes)
                {
                    await _confirmed.WaitAsync(waiting.Token);
                    Interlocked.Increment(ref _unconfirmed);
                    var length = Math.Min(PartBytes, bytes.Length - offset);
                    // Cancelling one call must not cut a frame short, which would end the whole session.
                    await SendAsync(new
                    {
                        type = "part",
                        stream = streamId,
                        index,
                        last = offset + length == bytes.Length,
                        data = Convert.ToBase64String(bytes, offset, length),
                    }, CancellationToken.None);
                }
            }
            finally
            {
                _largeSend.Release();
            }
        }
        catch (OperationCanceledException) when (_offline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new IOException("The tunnel is offline.");
        }

        return true;
    }
}
