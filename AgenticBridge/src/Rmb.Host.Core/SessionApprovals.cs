using System.Threading.Channels;
using Rmb.Tunnel;

namespace Rmb.Host.Core;

internal sealed class SessionApprovals
{
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(1);

    private readonly Lock _gate = new();
    // While a send is in progress, keep only the newest count.
    private readonly Channel<int> _changes = Channel.CreateBounded<int>(
        new BoundedChannelOptions(1) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });
    private int _pending;

    public bool TryOpen()
    {
        lock (_gate)
        {
            if (_pending == TunnelMessage.Approvals.MaxPending)
            {
                return false;
            }

            _changes.Writer.TryWrite(++_pending);
            return true;
        }
    }

    public void Close()
    {
        lock (_gate)
        {
            _changes.Writer.TryWrite(--_pending);
        }
    }

    public void Complete() => _changes.Writer.TryComplete();

    public async Task PublishAsync(TunnelPeer tunnel, RelayTlsStream transport)
    {
        var sent = 0;
        try
        {
            await foreach (var pending in _changes.Reader.ReadAllAsync())
            {
                if (pending == sent)
                {
                    continue;
                }

                using var deadline = new CancellationTokenSource(SendTimeout);
                try
                {
                    await tunnel.SendApprovalsAsync(pending, deadline.Token);
                }
                catch (OperationCanceledException exception) when (deadline.IsCancellationRequested)
                {
                    throw new IOException("Sending the pending approval count timed out.", exception);
                }
                catch (ObjectDisposedException exception)
                {
                    throw new IOException("The secure session closed while sending the pending approval count.", exception);
                }

                sent = pending;
            }
        }
        catch
        {
            // Unblock the secure session's reader so it can observe this failure and clean up.
            transport.Dispose();
            throw;
        }
    }
}
