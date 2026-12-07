using Rmb.Host.Core;
using Rmb.RelayClient;
using Rmb.Tunnel.Security;

namespace Rmb.Host;

internal sealed class HostPairing(HostSettings settings, string publicKey, IHostPrompts prompts, TimeProvider clock,
    Action<bool> requestChanged, Action<IReadOnlyList<ConnectedDevice>> pairedChanged, Action<string> write, Action<string> report)
{
    private static readonly TimeSpan RelayOfferLifetime = TimeSpan.FromMinutes(3);

    private readonly string _peerFile = Path.Combine(settings.DataDirectory, "peers.json");
    private readonly Dictionary<string, RelayPeer> _paired = DeviceStorage
        .ReadList<RelayPeer>(Path.Combine(settings.DataDirectory, "peers.json"))
        .ToDictionary(peer => peer.DeviceId, StringComparer.Ordinal);
    private readonly SemaphoreSlim _gate = new(1);
    private readonly HashSet<string> _removals = new(StringComparer.Ordinal);
    private readonly List<Task> _consents = [];
    private ConsentRequest? _request;

    // Pair changes and tunnel routing are both delivered on the relay reader.
    public RelayPeer? FindPeer(string peerId) => _paired.GetValueOrDefault(peerId);

    public IReadOnlyList<ConnectedDevice> PairedDevices => Array.AsReadOnly(_paired.Values
        .Select(peer => new ConnectedDevice(peer.DeviceId, peer.DeviceName)).ToArray());

    public async ValueTask OnRelayEventAsync(RelaySession session, RelayEvent relayEvent, CancellationToken cancellationToken)
    {
        if (relayEvent is not (RelayEvent.PairOffered or RelayEvent.PairCompleted or RelayEvent.PairRejected
            or RelayEvent.PairRevoked or RelayEvent.ControlError or RelayEvent.Disconnected))
        {
            return;
        }

        // Disconnect must clear pending commands even when the relay is stopping.
        await _gate.WaitAsync();
        try
        {
            switch (relayEvent)
            {
                case RelayEvent.PairOffered(var offer):
                    await OfferAsync(session, offer, cancellationToken);
                    break;
                case RelayEvent.PairCompleted(var peer) when _request is { Accepted: true } request
                    && request.Peer == peer:
                    ClearRequest();
                    DeviceStorage.Write(_peerFile, _paired.Values.Where(existing => existing.DeviceId != peer.DeviceId).Append(peer).ToArray());
                    _paired[peer.DeviceId] = peer;
                    pairedChanged(PairedDevices);
                    write($"PAIRED {peer.DeviceId} {peer.DeviceName}");
                    break;
                case RelayEvent.PairCompleted(var peer) when _request?.Peer.DeviceId == peer.DeviceId:
                    ClearRequest();
                    report($"Pairing completion did not match an accepted offer for {peer.DeviceId}.");
                    break;
                case RelayEvent.PairRejected(var peerId, var reason) when _request?.Peer.DeviceId == peerId:
                    if (reason == "expired" && !_request.Accepted)
                    {
                        write($"PAIR DENIED {peerId} timeout");
                    }

                    ClearRequest();
                    break;
                case RelayEvent.PairRevoked(var peerId):
                    if (_request?.Peer.DeviceId == peerId)
                    {
                        ClearRequest();
                    }

                    var wasPaired = _paired.ContainsKey(peerId);
                    if (wasPaired)
                    {
                        DeviceStorage.Write(_peerFile, _paired.Values.Where(peer => peer.DeviceId != peerId).ToArray());
                        _paired.Remove(peerId);
                        pairedChanged(PairedDevices);
                    }

                    if (_removals.Remove(peerId))
                    {
                        write($"REMOVED {peerId}");
                    }
                    else if (wasPaired)
                    {
                        write($"REVOKED {peerId}");
                    }

                    break;
                case RelayEvent.ControlError(var reason):
                    report($"The relay reported an error: {reason}.");
                    break;
                case RelayEvent.Disconnected:
                    ClearRequest();
                    _removals.Clear();
                    break;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task PairingAnswer => Volatile.Read(ref _request)?.Answered.Task ?? Task.CompletedTask;

    public async Task RemoveAsync(RelaySession session, string peerId, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!_removals.Contains(peerId))
            {
                await session.RevokePairAsync(peerId, cancellationToken);
                _removals.Add(peerId);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task WaitForConsentsAsync() => Task.WhenAll(_consents);

    private async Task OfferAsync(RelaySession session, PairOffer offer, CancellationToken cancellationToken)
    {
        if (_request is not null)
        {
            await session.RejectPairAsync(offer.Peer.DeviceId, cancellationToken);
            write($"PAIR DENIED {offer.Peer.DeviceId} owner");
            return;
        }

        var number = ConfirmationNumber.Compute(publicKey, offer.Peer.PublicKey);
        var request = new ConsentRequest(session, offer.Peer);
        Volatile.Write(ref _request, request);
        requestChanged(true);
        _consents.RemoveAll(task => task.IsCompletedSuccessfully);
        _consents.Add(AskConsentAsync(request, number, cancellationToken));
    }

    private async Task AskConsentAsync(ConsentRequest request, string number, CancellationToken relayCancellation)
    {
        var timeout = TimeSpan.FromSeconds(settings.ConsentTimeoutSeconds);
        var localDeadline = timeout < RelayOfferLifetime;
        using var deadline = new CancellationTokenSource(localDeadline ? timeout : RelayOfferLifetime, clock);
        var closed = request.Closed.Token;
        using var promptCancellation = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, closed, relayCancellation);
        try
        {
            bool accept;
            try
            {
                accept = await prompts.AskPairingAsync(new PairingRequest(request.Peer.DeviceId, request.Peer.DeviceName, number),
                    promptCancellation.Token).WaitAsync(promptCancellation.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested)
            {
                accept = false;
            }
            catch (Exception exception) when (!promptCancellation.IsCancellationRequested)
            {
                report($"Could not ask for pairing consent: {exception.GetType().Name}");
                accept = false;
            }

            await _gate.WaitAsync(relayCancellation).ConfigureAwait(false);
            try
            {
                if (_request != request)
                {
                    return;
                }

                if (deadline.IsCancellationRequested)
                {
                    if (localDeadline)
                    {
                        await DenyAsync(request, "timeout", relayCancellation).ConfigureAwait(false);
                    }
                    else
                    {
                        // At the relay's offer lifetime, the relay sends the expiry outcome.
                        requestChanged(false);
                    }
                }
                else if (accept)
                {
                    await request.Session.ConfirmPairAsync(request.Peer.DeviceId, relayCancellation).ConfigureAwait(false);
                    request.Accepted = true;
                    requestChanged(false);
                }
                else
                {
                    await DenyAsync(request, "owner", relayCancellation).ConfigureAwait(false);
                }
            }
            catch (IOException)
            {
                ClearRequest();
                throw;
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (OperationCanceledException) when (closed.IsCancellationRequested || relayCancellation.IsCancellationRequested)
        {
            // The offer already has an outcome, or the app is stopping.
        }
        catch (IOException exception)
        {
            report(deadline.IsCancellationRequested
                ? $"Could not reject the expired pairing request: {exception.Message}"
                : exception.Message);
        }
        finally
        {
            request.Answered.TrySetResult();
        }
    }

    private async Task DenyAsync(ConsentRequest request, string reason, CancellationToken cancellationToken)
    {
        ClearRequest();
        await request.Session.RejectPairAsync(request.Peer.DeviceId, cancellationToken);
        write($"PAIR DENIED {request.Peer.DeviceId} {reason}");
    }

    private void ClearRequest()
    {
        var request = _request;
        Volatile.Write(ref _request, null);
        if (request is not null)
        {
            request.Closed.Cancel();
            request.Closed.Dispose();
            requestChanged(false);
        }
    }

    private sealed class ConsentRequest(RelaySession session, RelayPeer peer)
    {
        public RelaySession Session { get; } = session;
        public RelayPeer Peer { get; } = peer;
        public CancellationTokenSource Closed { get; } = new();
        public TaskCompletionSource Answered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Accepted { get; set; }
    }
}
