namespace Rmb.Tunnel;

/// <summary>Feature names a peer can list in its hello. Contract M3e-C1 §1.1.</summary>
public static class TunnelFeatures
{
    /// <summary>The Bridge wants approvals messages from the Host.</summary>
    public const string Approvals = "approvals";

    /// <summary>The peer takes part in chat between the AI and the PC's owner. Contract M3j-C1 §1.3.</summary>
    public const string Chat = "chat";

    /// <summary>The Bridge can copy images to and from its user's PC. Contract M3n-C1 §5.6.</summary>
    public const string Images = "images";

    /// <summary>The peer takes MCP messages over 1 MiB in confirmed parts. Contract M3n-C1 §8.</summary>
    public const string LargeMessages = "large-messages";
}
