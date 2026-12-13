using System.Security.Authentication;
using System.Threading.Channels;
using Rmb.Tunnel;

namespace Rmb.Host.Core;

internal sealed class SessionChat
{
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(1);
    private readonly Channel<ChatEntry> _changes = Channel.CreateUnbounded<ChatEntry>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });

    public SessionChat(ConnectedDevice device, string pcName, TimeProvider clock, HostEngine engine)
    {
        Chat = new OwnerChat(device.DeviceId, device.Name, pcName, clock, TimeSpan.FromMinutes(2));
        Chat.Changed += entry =>
        {
            engine.RecordChat(device, entry);
            if (!_changes.Writer.TryWrite(entry))
            {
                throw new InvalidOperationException("The session's chat publisher has already closed.");
            }

            engine.NotifyChatChanged(device, entry);
        };
        Chat.WaitChanged += engine.RefreshChatWaits;
    }

    public OwnerChat Chat { get; }

    public async Task EndAsync()
    {
        try
        {
            Chat.End();
            await Chat.EndPublished.ConfigureAwait(false);
        }
        finally
        {
            _changes.Writer.TryComplete();
        }
    }

    public async Task PublishAsync(TunnelPeer tunnel, RelayTlsStream transport, Task catalogSent, CancellationToken cancellationToken)
    {
        try
        {
            await catalogSent.WaitAsync(cancellationToken).ConfigureAwait(false);
            await foreach (var entry in _changes.Reader.ReadAllAsync(cancellationToken))
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                deadline.CancelAfter(SendTimeout);
                try
                {
                    await tunnel.SendChatAsync(entry, deadline.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception) when (exception is OperationCanceledException or IOException
                    or ObjectDisposedException or AuthenticationException)
                {
                    throw new IOException("Could not send a chat entry to the paired device.", exception);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The session ended at the peer or lost its transport.
        }
        catch
        {
            // Unblock the session's reader so it can observe the failure and close the session.
            transport.Dispose();
            throw;
        }
    }
}
