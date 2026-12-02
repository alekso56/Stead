namespace Rmb.Bridge.Tray;

/// <summary>Whether the Bridge app opens its window when it starts (M3i-C1 §3).</summary>
public static class BridgeStartup
{
    public static bool ShouldOpenWindow(bool background, bool openRequested, int pairedPcs) =>
        openRequested || (!background && pairedPcs == 0);
}
