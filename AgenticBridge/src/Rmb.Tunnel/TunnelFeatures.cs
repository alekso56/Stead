namespace Rmb.Tunnel;

/// <summary>Feature names a peer can list in its hello. Contract M3e-C1 §1.1.</summary>
public static class TunnelFeatures
{
    /// <summary>The Bridge wants approvals messages from the Host.</summary>
    public const string Approvals = "approvals";
}
