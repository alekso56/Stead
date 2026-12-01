namespace Rmb.Tunnel.Security;

// SslStream can report both close_notify and a bare transport EOF as a zero-byte read.
// Report transport EOF as an error so an unauthenticated truncation cannot look like a clean close.
internal sealed class TlsTransport(Stream transport) : Stream
{
    public override bool CanRead => transport.CanRead;
    public override bool CanWrite => transport.CanWrite;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        RequireData(transport.Read(buffer, offset, count), count);

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var bytesRead = await transport.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        return RequireData(bytesRead, buffer.Length);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Write(byte[] buffer, int offset, int count) => transport.Write(buffer, offset, count);

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
        transport.WriteAsync(buffer, cancellationToken);

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        transport.WriteAsync(buffer, offset, count, cancellationToken);

    public override void Flush() => transport.Flush();
    public override Task FlushAsync(CancellationToken cancellationToken) => transport.FlushAsync(cancellationToken);
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            transport.Dispose();
        }

        base.Dispose(disposing);
    }

    public override ValueTask DisposeAsync() => transport.DisposeAsync();

    private static int RequireData(int bytesRead, int requested) => bytesRead == 0 && requested > 0
        ? throw new EndOfStreamException("The transport ended without a TLS close notification.")
        : bytesRead;
}
