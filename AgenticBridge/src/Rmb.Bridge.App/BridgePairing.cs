using System.Threading.Channels;
using Rmb.RelayClient;
using Rmb.Tunnel.Security;
using RelayLink = Rmb.RelayClient.RelayClient;

namespace Rmb.Bridge.App;

internal sealed record BridgePairResult(string? DeviceId, string? RefusalReason);

/// <summary>Pairs and revokes targets, reusing the active service connection when hosted.</summary>
internal sealed class BridgePairing(string directory)
{
    private event Func<RelayEvent, ValueTask>? Received;

    internal RelayLink? ServiceRelay { private get; set; }

    internal async ValueTask ObserveAsync(RelayEvent relayEvent)
    {
        if (Received is { } handlers)
        {
            foreach (Func<RelayEvent, ValueTask> handler in handlers.GetInvocationList())
            {
                await handler(relayEvent).ConfigureAwait(false);
            }
        }
    }

    internal async Task<BridgePairResult> PairAsync(
        string code, string alias, Action<RelayPeer, string> showConfirmation, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(alias);
        var settings = DeviceStorage.Read<BridgeSettings>(BridgeSettings.PathIn(directory));
        var targets = new PairedTargetStore(directory);
        using var identity = DeviceIdentity.LoadOrCreate(directory);
        using var pairingLock = new FileStream(Path.Combine(directory, "pair.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
        if (targets.Read().Any(target => target.Alias == alias))
        {
            throw new ArgumentException($"The alias '{alias}' is already in use.", nameof(alias));
        }

        var outcomes = Channel.CreateUnbounded<RelayEvent>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        RelayPeer? offered = null;
        async ValueTask ReadOutcomeAsync(RelayEvent relayEvent)
        {
            if (relayEvent is RelayEvent.PairCompleted(var completed)
                && Volatile.Read(ref offered) is { } peer && completed.DeviceId == peer.DeviceId)
            {
                try
                {
                    if (completed != peer)
                    {
                        throw new IOException("Pairing completion did not match the offered device.");
                    }

                    // Persist before the service reads a later revocation for this peer.
                    await targets.AddAsync(new PairedTarget(alias, peer), cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    outcomes.Writer.TryComplete(exception);
                    return;
                }
                outcomes.Writer.TryWrite(relayEvent);
            }
            else if (relayEvent is RelayEvent.PairRejected or RelayEvent.PairRevoked)
            {
                outcomes.Writer.TryWrite(relayEvent);
            }
        }

        Received += ReadOutcomeAsync;
        try
        {
            await using var commandRelay = StartCommandRelay(settings, identity, reportControlErrors: true);
            var relay = ServiceRelay ?? commandRelay!;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(4));
            try
            {
                var session = await relay.WaitUntilConnectedAsync(timeout.Token);
                var claim = await session.ClaimPairingCodeAsync(code, timeout.Token);
                if (claim.Offer is not { } offer)
                {
                    return Refused(claim.RefusalReason ?? throw new IOException("Missing pairing refusal reason."));
                }

                var peer = offer.Peer;
                Volatile.Write(ref offered, peer);
                showConfirmation(peer, ConfirmationNumber.Compute(identity.PublicKey, peer.PublicKey));
                try
                {
                    await session.ConfirmPairAsync(peer.DeviceId, timeout.Token);
                }
                catch (IOException exception)
                {
                    Console.Error.WriteLine($"Could not send pairing confirmation: {exception.Message}");
                }

                while (true)
                {
                    switch (await outcomes.Reader.ReadAsync(timeout.Token))
                    {
                        case RelayEvent.PairCompleted(var completed) when completed.DeviceId == peer.DeviceId:
                            return new BridgePairResult(peer.DeviceId, null);
                        case RelayEvent.PairRejected(var peerId, var reason) when peerId == peer.DeviceId:
                            return Refused(reason);
                        case RelayEvent.PairRevoked(var peerId) when peerId == peer.DeviceId:
                            return Refused("denied");
                    }
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return Refused("timeout");
            }
            catch (ChannelClosedException exception) when (exception.InnerException is { } failure)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
                throw;
            }
        }
        finally
        {
            Received -= ReadOutcomeAsync;
        }
    }

    internal async Task<string?> RemoveAsync(string alias, CancellationToken cancellationToken)
    {
        var targets = new PairedTargetStore(directory);
        if (targets.Read().SingleOrDefault(target => target.Alias == alias) is not { } target)
        {
            return null;
        }

        var settings = DeviceStorage.Read<BridgeSettings>(BridgeSettings.PathIn(directory));
        using var identity = DeviceIdentity.LoadOrCreate(directory);
        var revoked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var peerId = target.Peer.DeviceId;
        ValueTask ReadRevocationAsync(RelayEvent relayEvent)
        {
            if (relayEvent is RelayEvent.PairRevoked(var removed) && removed == peerId)
            {
                revoked.TrySetResult();
            }

            return ValueTask.CompletedTask;
        }

        Received += ReadRevocationAsync;
        try
        {
            await using var commandRelay = StartCommandRelay(settings, identity, reportControlErrors: false);
            var relay = ServiceRelay ?? commandRelay!;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                var session = await relay.WaitUntilConnectedAsync(deadline.Token);
                await session.RevokePairAsync(peerId, deadline.Token);
                await revoked.Task.WaitAsync(deadline.Token);
                await targets.RemoveAsync(peerId, deadline.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException("Timed out removing the paired target.");
            }

            return peerId;
        }
        finally
        {
            Received -= ReadRevocationAsync;
        }
    }

    private RelayLink? StartCommandRelay(BridgeSettings settings, DeviceIdentity identity, bool reportControlErrors)
    {
        if (ServiceRelay is not null)
        {
            return null;
        }

        return RelayLink.Start(settings.RelayUrl, identity, settings.DeviceName, async (_, relayEvent, _) =>
        {
            await ObserveAsync(relayEvent).ConfigureAwait(false);
            if (reportControlErrors && relayEvent is RelayEvent.ControlError(var reason))
            {
                Console.Error.WriteLine($"The relay reported an error: {reason}.");
            }
        }, Console.Error.WriteLine);
    }

    private static BridgePairResult Refused(string reason) => new(null, reason);
}
