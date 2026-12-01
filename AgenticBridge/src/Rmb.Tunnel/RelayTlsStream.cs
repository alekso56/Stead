using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Channels;
using Rmb.RelayClient;
using Rmb.Tunnel.Security;

namespace Rmb.Tunnel;

/// <summary>Transports the TLS byte stream of one attempt inside relay data frames.</summary>
public sealed class RelayTlsStream : Stream
{
    private const byte DataFrame = 0x02;
    private const byte NoticeFrame = 0x03;
    private const int HeaderBytes = 1 + sizeof(uint);
    private const int MaxReasonBytes = 32;
    private const int MaxBufferedFrames = 1024;
    private const int MaxBufferedBytes = 4 * RelaySession.MaxPayloadBytes;
    private static readonly TimeSpan HandshakeLimit = TimeSpan.FromSeconds(10);

    private readonly RelaySession _relay;
    private readonly string _peerId;
    private readonly CancellationTokenSource _stop = new();
    private readonly CancellationToken _stopped;
    private readonly Channel<ReadOnlyMemory<byte>> _frames = Channel.CreateBounded<ReadOnlyMemory<byte>>(
        new BoundedChannelOptions(MaxBufferedFrames) { SingleReader = true });
    private ReadOnlyMemory<byte> _readBuffer;
    private int _bufferedBytes;
    private IOException? _closure;

    public RelayTlsStream(RelaySession relay, string peerId, uint sessionNumber)
    {
        ArgumentOutOfRangeException.ThrowIfZero(sessionNumber);
        _relay = relay;
        _peerId = peerId;
        _stopped = _stop.Token;
        SessionNumber = sessionNumber;
    }

    public uint SessionNumber { get; }

    public static uint NewSessionNumber()
    {
        Span<byte> bytes = stackalloc byte[sizeof(uint)];
        uint number;
        do
        {
            RandomNumberGenerator.Fill(bytes);
            number = BinaryPrimitives.ReadUInt32BigEndian(bytes);
        } while (number == 0);

        return number;
    }

    public static bool TryReadFrame(ReadOnlyMemory<byte> payload, out uint number, out ReadOnlyMemory<byte> bytes)
    {
        number = 0;
        bytes = default;
        if (payload.Length <= HeaderBytes || payload.Span[0] != DataFrame)
        {
            return false;
        }

        number = BinaryPrimitives.ReadUInt32BigEndian(payload.Span[1..]);
        bytes = payload[HeaderBytes..];
        return number != 0;
    }

    /// <summary>Builds a notice frame for a single session attempt.</summary>
    public static ReadOnlyMemory<byte> CreateNotice(uint sessionNumber, string reason)
    {
        ArgumentOutOfRangeException.ThrowIfZero(sessionNumber);
        if (reason is null || reason.Length is < 1 or > MaxReasonBytes
            || reason.AsSpan().ContainsAnyExceptInRange(' ', '~'))
        {
            throw new ArgumentException("A notice reason must contain 1–32 printable ASCII characters.", nameof(reason));
        }

        var payload = new byte[HeaderBytes + reason.Length];
        payload[0] = NoticeFrame;
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(1), sessionNumber);
        Encoding.ASCII.GetBytes(reason, payload.AsSpan(HeaderBytes));
        return payload;
    }

    /// <summary>Reads a well-formed notice frame.</summary>
    public static bool TryReadNotice(ReadOnlyMemory<byte> payload, out uint sessionNumber, out string reason)
    {
        sessionNumber = 0;
        reason = string.Empty;
        var frame = payload.Span;
        if (frame.Length is <= HeaderBytes or > HeaderBytes + MaxReasonBytes || frame[0] != NoticeFrame)
        {
            return false;
        }

        var number = BinaryPrimitives.ReadUInt32BigEndian(frame[1..]);
        var reasonBytes = frame[HeaderBytes..];
        if (number == 0 || reasonBytes.ContainsAnyExceptInRange((byte)' ', (byte)'~'))
        {
            return false;
        }

        sessionNumber = number;
        reason = Encoding.ASCII.GetString(reasonBytes);
        return true;
    }

    /// <summary>Ends this attempt with <see cref="SessionRefusedException"/>.</summary>
    public void Refuse(string reason) => End(new SessionRefusedException(reason));

    public Task<SecureConnection> ConnectAsync(
        X509Certificate2 certificate, string pinnedKey, CancellationToken cancellationToken) =>
        AuthenticateAsync(SecureChannel.ConnectAsync, certificate, pinnedKey, cancellationToken);

    public Task<SecureConnection> AcceptAsync(
        X509Certificate2 certificate, string pinnedKey, CancellationToken cancellationToken) =>
        AuthenticateAsync(SecureChannel.AcceptAsync, certificate, pinnedKey, cancellationToken);

    public void Receive(ReadOnlyMemory<byte> bytes)
    {
        if (Volatile.Read(ref _closure) is not null)
        {
            return;
        }

        if (Interlocked.Add(ref _bufferedBytes, bytes.Length) > MaxBufferedBytes || !_frames.Writer.TryWrite(bytes))
        {
            // The relay reader also delivers presence and revocations for every peer.
            // End a backed-up attempt instead of blocking that reader.
            Interlocked.Add(ref _bufferedBytes, -bytes.Length);
            End(new IOException("The relay TLS receive buffer is full."));
        }
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ThrowIfClosed();
        if (buffer.IsEmpty)
        {
            return 0;
        }

        if (_readBuffer.IsEmpty && Volatile.Read(ref _closure) is null
            && await _frames.Reader.WaitToReadAsync(cancellationToken)
            && _frames.Reader.TryRead(out _readBuffer))
        {
            Interlocked.Add(ref _bufferedBytes, -_readBuffer.Length);
        }

        ThrowIfClosed();
        if (_readBuffer.IsEmpty)
        {
            return 0;
        }

        var count = Math.Min(buffer.Length, _readBuffer.Length);
        _readBuffer[..count].CopyTo(buffer);
        _readBuffer = _readBuffer[count..];
        return count;
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ThrowIfClosed();
        using var sending = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stopped);
        try
        {
            while (!buffer.IsEmpty)
            {
                var count = Math.Min(buffer.Length, RelaySession.MaxPayloadBytes - HeaderBytes);
                var payload = new byte[HeaderBytes + count];
                payload[0] = DataFrame;
                BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(1), SessionNumber);
                buffer[..count].CopyTo(payload.AsMemory(HeaderBytes));
                await _relay.SendDataAsync(_peerId, payload, sending.Token);
                buffer = buffer[count..];
            }
        }
        catch (OperationCanceledException) when (_stopped.IsCancellationRequested)
        {
            ThrowIfClosed();
            throw;
        }
    }

    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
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

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            End();
        }

        base.Dispose(disposing);
    }

    private void End(IOException? failure = null)
    {
        failure ??= new IOException("The relay TLS transport is closed.");
        if (Interlocked.CompareExchange(ref _closure, failure, null) is null)
        {
            _frames.Writer.TryComplete();
            _stop.Cancel();
            _stop.Dispose();
        }
    }

    private void ThrowIfClosed()
    {
        var failure = Volatile.Read(ref _closure);
        if (failure is SessionRefusedException refused)
        {
            throw new SessionRefusedException(refused.Reason);
        }

        if (failure is not null)
        {
            throw new IOException(failure.Message, failure);
        }
    }

    private async Task<SecureConnection> AuthenticateAsync(
        Func<Stream, X509Certificate2, string, CancellationToken, Task<SecureConnection>> authenticate,
        X509Certificate2 certificate, string pinnedKey, CancellationToken cancellationToken)
    {
        ThrowIfClosed();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(HandshakeLimit);
        try
        {
            var connection = await authenticate(this, certificate, pinnedKey, deadline.Token);
            if (Volatile.Read(ref _closure) is SessionRefusedException refusal)
            {
                await connection.DisposeAsync();
                throw new SessionRefusedException(refusal.Reason);
            }

            return connection;
        }
        catch when (Volatile.Read(ref _closure) is SessionRefusedException refused)
        {
            throw new SessionRefusedException(refused.Reason);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("The TLS handshake exceeded 10 seconds.", exception);
        }
    }
}
