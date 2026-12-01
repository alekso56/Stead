namespace Rmb.Bridge.Presentation;

/// <summary>The status text of a PC in the Bridge's list. Contract M3e-C1 §1.3.</summary>
public static class PcStatus
{
    public static string Text(bool online, int pendingApprovals)
    {
        if (!online)
        {
            return "Offline";
        }

        return pendingApprovals > 0 ? "Waiting for approval" : "Online";
    }
}
