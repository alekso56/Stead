using System.Text.Json;
using System.Threading.Channels;
using Rmb.RelayClient;

namespace Rmb.Tunnel;

/// <summary>Adapts one peer stream to newline-delimited JSON-RPC for the MCP SDK.</summary>
public sealed class TunnelStream : Stream
{
    // An SDK response can serialize its result before the request ID. Retain enough of
    // the local line to parse a fully escaped 10 MiB Files result and reject it by ID.
    private const int MaxRpcLineBytes = 64 * 1024 * 1024;

    private readonly TunnelPeer _peer;
    private readonly Channel<byte[]> _incoming = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(16)
    {
        SingleReader = true,
    });
    private readonly MemoryStream _outgoingLine = new();
    private readonly CancellationTokenSource _closed = new();
    private ReadOnlyMemory<byte> _readBuffer;
    private int _disposed;

    internal TunnelStream(TunnelPeer peer, int id, string server)
    {
        _peer = peer;
        Id = id;
        Server = server;
        Disconnected = _closed.Token;
    }

    public int Id { get; }
    public string Server { get; }
    public CancellationToken Disconnected { get; }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    internal bool TryReceive(JsonElement message)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(message, TunnelPeer.WireJson);
        var line = new byte[json.Length + 1];
        json.CopyTo(line, 0);
        line[^1] = (byte)'\n';
        return _incoming.Writer.TryWrite(line);
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.IsEmpty || Disconnected.IsCancellationRequested)
        {
            return 0;
        }

        if (_readBuffer.IsEmpty)
        {
            if (!await _incoming.Reader.WaitToReadAsync(cancellationToken) || Disconnected.IsCancellationRequested)
            {
                return 0;
            }

            _readBuffer = await _incoming.Reader.ReadAsync(cancellationToken);
        }

        var count = Math.Min(buffer.Length, _readBuffer.Length);
        _readBuffer[..count].CopyTo(buffer);
        _readBuffer = _readBuffer[count..];
        return count;
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (Disconnected.IsCancellationRequested)
        {
            throw new IOException("The tunnel stream is offline.");
        }

        try
        {
            while (!buffer.IsEmpty)
            {
                var newline = buffer.Span.IndexOf((byte)'\n');
                var fragment = newline < 0 ? buffer : buffer[..newline];
                if (fragment.Length > MaxRpcLineBytes - _outgoingLine.Length)
                {
                    throw new IOException("The MCP message exceeds the tunnel's local line limit.");
                }

                _outgoingLine.Write(fragment.Span);

                if (newline < 0)
                {
                    return;
                }

                if (_outgoingLine.Length > 0)
                {
                    await SendLineAsync(cancellationToken);
                }

                buffer = buffer[(newline + 1)..];
            }
        }
        catch (Exception exception) when (exception is IOException or JsonException)
        {
            Dispose();
            throw;
        }
    }

    private async Task SendLineAsync(CancellationToken cancellationToken)
    {
        var bytes = _outgoingLine.GetBuffer().AsMemory(0, (int)_outgoingLine.Length);
        try
        {
            using var document = JsonDocument.Parse(bytes);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new JsonException("Expected an outgoing JSON-RPC object.");
            }

            await _peer.SendMcpAsync(Id, document.RootElement, cancellationToken);
        }
        finally
        {
            _outgoingLine.SetLength(0);
            if (_outgoingLine.Capacity > RelaySession.MaxPayloadBytes)
            {
                _outgoingLine.Capacity = 0;
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _closed.Cancel();
            _incoming.Writer.TryComplete();
        }

        // The SDK may still be unwinding a write when the peer closes the stream.
        base.Dispose(disposing);
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Write(byte[] buffer, int offset, int count) =>
        WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush() { }
    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}

