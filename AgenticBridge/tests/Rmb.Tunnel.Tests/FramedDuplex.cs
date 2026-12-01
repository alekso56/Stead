using System.Threading.Channels;

namespace Rmb.Tunnel.Tests;

/// <summary>
/// Two connected stream ends standing in for a relay. Every write becomes one frame, as a relay
/// data frame would; frames can be recorded, changed, repeated or injected on the way.
/// </summary>
public sealed class FramedDuplex
{
    private readonly End _a;
    private readonly End _b;

    public FramedDuplex()
    {
        _a = new End(this, isA: true);
        _b = new End(this, isA: false);
    }

    /// <summary>The Bridge side (TLS client).</summary>
    public Stream A => _a;

    /// <summary>The Host side (TLS server).</summary>
    public Stream B => _b;

    public List<byte[]> FramesFromA { get; } = [];

    public List<byte[]> FramesFromB { get; } = [];

    /// <summary>Changes frames from A to B. Returns the frames to deliver instead.</summary>
    public Func<byte[], IEnumerable<byte[]>>? FilterFromA { get; set; }

    private void Deliver(bool fromA, byte[] frame)
    {
        var record = fromA ? FramesFromA : FramesFromB;
        lock (record)
        {
            record.Add(frame);
        }

        var target = fromA ? _b : _a;
        var frames = fromA && FilterFromA is { } filter ? filter(frame) : [frame];
        foreach (var delivered in frames)
        {
            target.Incoming.Writer.TryWrite(delivered);
        }
    }

    private void Close(bool fromA) => (fromA ? _b : _a).Incoming.Writer.TryComplete();

    private sealed class End(FramedDuplex owner, bool isA) : Stream
    {
        private ReadOnlyMemory<byte> _pending;

        public Channel<byte[]> Incoming { get; } = Channel.CreateUnbounded<byte[]>();

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_pending.IsEmpty)
            {
                if (!await Incoming.Reader.WaitToReadAsync(cancellationToken))
                {
                    return 0;
                }

                _pending = await Incoming.Reader.ReadAsync(cancellationToken);
            }

            var count = Math.Min(buffer.Length, _pending.Length);
            _pending[..count].CopyTo(buffer);
            _pending = _pending[count..];
            return count;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            owner.Deliver(isA, buffer.ToArray());
            return ValueTask.CompletedTask;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override void Write(byte[] buffer, int offset, int count) => owner.Deliver(isA, buffer.AsSpan(offset, count).ToArray());

        public override void Flush() { }
        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                owner.Close(isA);
            }

            base.Dispose(disposing);
        }
    }
}
