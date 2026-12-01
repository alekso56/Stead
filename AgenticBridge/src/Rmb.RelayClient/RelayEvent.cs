namespace Rmb.RelayClient;

public sealed record RelayPeer(string DeviceId, string DeviceName, string PublicKey);

public sealed record PairingCode(string Code, DateTimeOffset ExpiresAt);

public sealed record PairOffer(RelayPeer Peer, DateTimeOffset ExpiresAt);

public sealed record PairClaim(PairOffer? Offer, string? RefusalReason);

public abstract record RelayEvent
{
    public sealed record Connected : RelayEvent;
    public sealed record Disconnected : RelayEvent;
    public sealed record PairOffered(PairOffer Offer) : RelayEvent;
    public sealed record PairCompleted(RelayPeer Peer) : RelayEvent;
    public sealed record PairRejected(string PeerId, string Reason) : RelayEvent;
    public sealed record PairRevoked(string PeerId) : RelayEvent;
    public sealed record ControlError(string Reason) : RelayEvent;
    public sealed record PeerStatus(string PeerId, bool Online) : RelayEvent;
    public sealed record Data(string PeerId, ReadOnlyMemory<byte> Payload) : RelayEvent;
    public sealed record DataRefused(string PeerId, string Reason) : RelayEvent;
}

