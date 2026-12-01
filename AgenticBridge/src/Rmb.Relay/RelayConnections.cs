namespace Rmb.Relay;

internal sealed partial class RelayConnections(
    RelayStore store, TimeProvider clock, IConfiguration configuration, ILogger<RelayConnections> logger) : IDisposable
{
    // Serialize presence transitions and their notifications with pair and routing decisions.
    private readonly Lock _gate = new();
    private readonly Dictionary<string, List<RelaySocket>> _online = [];

    public void Connect(DeviceIdentity device, RelaySocket socket)
    {
        lock (_gate)
        {
            store.Register(device, clock.GetUtcNow());
            var peers = store.GetPeers(device.DeviceId);
            var firstConnection = !_online.TryGetValue(device.DeviceId, out var sessions);
            if (sessions is null)
            {
                sessions = [];
                _online.Add(device.DeviceId, sessions);
            }

            sessions.Add(socket);
            socket.SendJson(new { type = "auth.ok", device.DeviceId });
            foreach (var peer in peers)
            {
                if (!_online.TryGetValue(peer, out var peerSessions))
                {
                    continue;
                }

                socket.SendJson(new { type = "peer.status", peer, online = true });
                if (firstConnection && peer != device.DeviceId)
                {
                    SendPresence(peerSessions, device.DeviceId, online: true);
                }
            }

            logger.LogInformation("Device {DeviceId} connected", device.DeviceId);
        }
    }

    public void Disconnect(string deviceId, RelaySocket socket)
    {
        lock (_gate)
        {
            if (!_online.TryGetValue(deviceId, out var sessions) || !sessions.Remove(socket))
            {
                return;
            }

            if (sessions.Count == 0)
            {
                _online.Remove(deviceId);
                foreach (var peer in store.GetPeers(deviceId))
                {
                    if (_online.TryGetValue(peer, out var peerSessions))
                    {
                        SendPresence(peerSessions, deviceId, online: false);
                    }
                }
            }

            store.RecordLastSeen(deviceId, clock.GetUtcNow());
            logger.LogInformation("Device {DeviceId} disconnected", deviceId);
        }
    }

    public void ForwardData(string deviceId, RelaySocket sender, byte[] frame)
    {
        var address = frame.AsSpan(1, DeviceIdentity.IdSize);
        var peer = Convert.ToHexStringLower(address);
        lock (_gate)
        {
            if (!store.ArePaired(deviceId, peer))
            {
                RefuseData(sender, deviceId, peer, "not_paired");
                return;
            }

            if (_online.TryGetValue(peer, out var sessions))
            {
                Convert.FromHexString(deviceId).CopyTo(address);
                // Prefer the newest session so a reconnect does not duplicate deliveries.
                for (var index = sessions.Count - 1; index >= 0; index--)
                {
                    if (sessions[index].TrySendBinary(frame))
                    {
                        return;
                    }
                }
            }

            RefuseData(sender, deviceId, peer, "peer_offline");
        }
    }

    private static void SendPresence(IEnumerable<RelaySocket> sessions, string peer, bool online)
    {
        foreach (var session in sessions)
        {
            session.SendJson(new { type = "peer.status", peer, online });
        }
    }

    private bool HasOpenConnection(string deviceId) =>
        _online.TryGetValue(deviceId, out var sessions) && sessions.Any(session => session.IsOpen);

    private void SendToDevice<T>(string deviceId, T frame)
    {
        if (_online.TryGetValue(deviceId, out var sessions))
        {
            foreach (var session in sessions)
            {
                session.SendJson(frame);
            }
        }
    }

    private void RefuseData(RelaySocket sender, string deviceId, string peer, string reason)
    {
        logger.LogWarning("Data refused from device {DeviceId} to device {PeerId}: {Reason}", deviceId, peer, reason);
        sender.SendJson(new { type = "data.refused", peer, reason });
    }
}
