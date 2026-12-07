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

    /// <summary>The chat line of a PC (contract M3j-C1 §7.4).</summary>
    public static string ChatText(bool online, bool chatSettingOn, bool pcHasChat)
    {
        if (!online || !chatSettingOn)
        {
            return string.Empty;
        }

        return pcHasChat
            ? "Chat on"
            : "Chat isn't available: RemoteHelp on this PC is older than 0.3.5, or a server there is named \"chat\".";
    }
}
