namespace Rmb.Relay;

internal sealed partial class RelayConnections
{
    private static readonly TimeSpan PendingLifetime = TimeSpan.FromMinutes(3);

    private readonly Dictionary<DevicePair, PendingPair> _pending = [];
    private readonly RollingPairingLimit _claimLimit = new(clock,
        RollingPairingLimit.ReadLimit(configuration, "RELAY_CLAIM_LIMIT_PER_HOUR", defaultLimit: 20));
    private readonly RollingPairingLimit _createLimit = new(clock,
        RollingPairingLimit.ReadLimit(configuration, "RELAY_CREATE_LIMIT_PER_HOUR", defaultLimit: 10));

    public void CreatePairingCode(string deviceId, RelaySocket socket, string requestId)
    {
        lock (_gate)
        {
            if (!_createLimit.TryCount(deviceId))
            {
                RefusePairing(socket, deviceId, requestId, "rate_limited");
                return;
            }

            var (code, expiresAt) = store.CreateCode(deviceId, clock.GetUtcNow());
            socket.SendJson(new { type = "pair.code", requestId, code, expiresAt });
        }
    }

    public void ClaimPairingCode(DeviceIdentity claimer, RelaySocket socket, string requestId, string? code, string sourceAddress)
    {
        lock (_gate)
        {
            if (!_claimLimit.TryCount(sourceAddress))
            {
                RefusePairing(socket, claimer.DeviceId, requestId, "rate_limited");
                return;
            }

            var (owner, refusalReason) = store.ClaimCode(code, clock.GetUtcNow(), HasOpenConnection);
            if (owner is null)
            {
                RefusePairing(socket, claimer.DeviceId, requestId, refusalReason!);
                return;
            }

            var pair = new PendingPair(owner, claimer, clock.GetTimestamp());
            var expiresAt = clock.GetUtcNow() + PendingLifetime;
            // A consent frame identifies the other device, so there can be only one current offer per pair.
            RemovePending(pair.Devices);
            _pending.Add(pair.Devices, pair);
            pair.Timer = clock.CreateTimer(_ => ExpireIfCurrent(pair), null, PendingLifetime, Timeout.InfiniteTimeSpan);

            socket.SendJson(new { type = "pair.offer", requestId, peer = owner, expiresAt });
            SendToDevice(owner.DeviceId, new { type = "pair.offer", peer = claimer, expiresAt });
        }
    }

    public void ConfirmPair(string deviceId, RelaySocket socket, string peerId)
    {
        lock (_gate)
        {
            var pair = FindPending(deviceId, socket, peerId);
            if (pair is null || !pair.Confirm(deviceId))
            {
                return;
            }

            var (owner, claimer) = (pair.Owner.DeviceId, pair.Claimer.DeviceId);
            store.RecordPair(owner, claimer, clock.GetUtcNow());
            RemovePending(pair.Devices);

            SendToDevice(owner, new { type = "pair.completed", peer = pair.Claimer });
            SendToDevice(claimer, new { type = "pair.completed", peer = pair.Owner });
            if (HasOpenConnection(claimer))
            {
                SendToDevice(owner, new { type = "peer.status", peer = claimer, online = true });
            }

            if (HasOpenConnection(owner))
            {
                SendToDevice(claimer, new { type = "peer.status", peer = owner, online = true });
            }

            logger.LogInformation("Paired devices {DeviceId} and {PeerId}", owner, claimer);
        }
    }

    public void RejectPair(string deviceId, RelaySocket socket, string peerId)
    {
        lock (_gate)
        {
            if (FindPending(deviceId, socket, peerId) is { } pair)
            {
                EndPending(pair, "denied");
            }
        }
    }

    public void RevokePair(string deviceId, string peerId)
    {
        lock (_gate)
        {
            store.DeletePair(deviceId, peerId);
            // A confirmation already in transit must not restore a revoked pair.
            RemovePending(DevicePair.Between(deviceId, peerId));
            SendToDevice(deviceId, new { type = "pair.revoked", peer = peerId });
            if (deviceId != peerId)
            {
                SendToDevice(peerId, new { type = "pair.revoked", peer = deviceId });
            }

            logger.LogInformation("Device {DeviceId} revoked pair with {PeerId}", deviceId, peerId);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var pair in _pending.Values)
            {
                pair.Timer?.Dispose();
            }

            _pending.Clear();
        }
    }

    private PendingPair? FindPending(string deviceId, RelaySocket socket, string peerId)
    {
        if (_pending.TryGetValue(DevicePair.Between(deviceId, peerId), out var pair))
        {
            if (clock.GetElapsedTime(pair.ClaimedAt) < PendingLifetime)
            {
                return pair;
            }

            EndPending(pair, "expired");
        }

        socket.SendJson(new { type = "error", reason = "unknown_pair" });
        return null;
    }

    private void ExpireIfCurrent(PendingPair pair)
    {
        lock (_gate)
        {
            if (_pending.TryGetValue(pair.Devices, out var current) && current == pair)
            {
                EndPending(pair, "expired");
            }
        }
    }

    private void EndPending(PendingPair pair, string reason)
    {
        RemovePending(pair.Devices);
        var (owner, claimer) = (pair.Owner.DeviceId, pair.Claimer.DeviceId);
        SendToDevice(owner, new { type = "pair.rejected", peer = claimer, reason });
        if (owner != claimer)
        {
            SendToDevice(claimer, new { type = "pair.rejected", peer = owner, reason });
        }

        logger.LogInformation("Pairing between devices {DeviceId} and {PeerId} ended: {Reason}", owner, claimer, reason);
    }

    private void RemovePending(DevicePair devices)
    {
        if (_pending.Remove(devices, out var pair))
        {
            pair.Timer?.Dispose();
        }
    }

    private void RefusePairing(RelaySocket socket, string deviceId, string requestId, string reason)
    {
        logger.LogWarning("Pairing refused for device {DeviceId}: {Reason}", deviceId, reason);
        socket.SendJson(new { type = "pair.refused", requestId, reason });
    }

    private sealed class PendingPair(DeviceIdentity owner, DeviceIdentity claimer, long claimedAt)
    {
        private bool _ownerConfirmed;
        private bool _claimerConfirmed;

        public DeviceIdentity Owner { get; } = owner;
        public DeviceIdentity Claimer { get; } = claimer;
        public DevicePair Devices { get; } = DevicePair.Between(owner.DeviceId, claimer.DeviceId);
        public long ClaimedAt { get; } = claimedAt;
        public ITimer? Timer { get; set; }

        public bool Confirm(string deviceId)
        {
            if (deviceId == Owner.DeviceId)
            {
                _ownerConfirmed = true;
            }
            else
            {
                _claimerConfirmed = true;
            }

            return _ownerConfirmed && _claimerConfirmed;
        }
    }
}
