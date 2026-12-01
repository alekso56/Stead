using System.Buffers.Binary;
using System.Net.Security;
using System.Security.Authentication;

namespace Rmb.Tunnel.Security;

/// <summary>An established TLS connection carrying length-prefixed messages.</summary>
public sealed class SecureConnection : IAsyncDisposable
{
    private const int MaxMessageBytes = 1024 * 1024;

    private readonly SslStream _stream;
    private readonly SemaphoreSlim _sendGate = new(1);
    private readonly SemaphoreSlim _receiveGate = new(1);
    private int _closed;

    internal SecureConnection(SslStream stream)
    {
        _stream = stream;
        Protocol = stream.SslProtocol;
        CipherSuite = stream.NegotiatedCipherSuite;
    }

    public SslProtocols Protocol { get; }

    public TlsCipherSuite CipherSuite { get; }

    public async Task SendAsync(ReadOnlyMemory<byte> message, CancellationToken cancellationToken)
    {
        if (message.Length > MaxMessageBytes)
        {
            throw new ArgumentException("A secure channel message cannot exceed 1 MiB.", nameof(message));
        }

        await _sendGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfClosed();
            var header = new byte[sizeof(uint)];
            BinaryPrimitives.WriteUInt32BigEndian(header, (uint)message.Length);
            await _stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
            if (!message.IsEmpty)
            {
                await _stream.WriteAsync(message, cancellationToken).ConfigureAwait(false);
            }

            await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or AuthenticationException or OperationCanceledException)
        {
            Abort();
            throw;
        }
        finally
        {
            _sendGate.Release();
        }
    }

    public async Task<ReadOnlyMemory<byte>?> ReceiveAsync(CancellationToken cancellationToken)
    {
        await _receiveGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfClosed();
            var header = new byte[sizeof(uint)];
            var bytesRead = await _stream.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, cancellationToken)
                .ConfigureAwait(false);
            if (bytesRead == 0)
            {
                return null;
            }

            if (bytesRead != header.Length)
            {
                throw new EndOfStreamException("The secure channel closed partway through a message header.");
            }

            var length = BinaryPrimitives.ReadUInt32BigEndian(header);
            if (length > MaxMessageBytes)
            {
                throw new IOException("The peer sent a secure channel message longer than 1 MiB.");
            }

            var message = new byte[length];
            await _stream.ReadExactlyAsync(message, cancellationToken).ConfigureAwait(false);
            return message;
        }
        catch (Exception exception) when (exception is IOException or AuthenticationException or OperationCanceledException)
        {
            Abort();
            throw;
        }
        finally
        {
            _receiveGate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _sendGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Interlocked.Exchange(ref _closed, 1) == 0)
            {
                try
                {
                    await _stream.ShutdownAsync().ConfigureAwait(false);
                    await _stream.FlushAsync().ConfigureAwait(false);
                }
                finally
                {
                    await _stream.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _sendGate.Release();
        }
    }

    private void ThrowIfClosed()
    {
        if (Volatile.Read(ref _closed) != 0)
        {
            throw new IOException("The secure channel is closed.");
        }
    }

    private void Abort()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0)
        {
            _stream.Dispose();
        }
    }
}
