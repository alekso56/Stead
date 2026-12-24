using Rmb.Host.Core;

namespace Rmb.Host.Presentation;

public enum TrayState
{
    NotSharing,
    Ready,
    Connected,
    WaitingForYou,
}

public static class TrayStates
{
    public static TrayState From(HostSnapshot snapshot) => snapshot switch
    {
        { PendingApprovals: > 0 } or { PairingRequestOpen: true } => TrayState.WaitingForYou,
        { Sessions.Count: > 0 } => TrayState.Connected,
        { SharingPaused: true } or { RelayOnline: false } => TrayState.NotSharing,
        _ => TrayState.Ready,
    };

    // First, so that shortening a long tooltip never hides it (M3n-C1 §3.3).
    public static string Tooltip(HostSnapshot snapshot) =>
        snapshot.Unattended is null ? StateText(snapshot) : $"Runs without asking · {StateText(snapshot)}";

    private static string StateText(HostSnapshot snapshot) => From(snapshot) switch
    {
        TrayState.WaitingForYou => "Waiting for you",
        TrayState.Connected => ConnectedText(snapshot.Sessions),
        TrayState.Ready => "Ready: nobody connected",
        _ => "Not sharing",
    };

    internal static string ConnectedText(IReadOnlyList<ConnectedDevice> sessions) => $"AI connected: {DeviceNames(sessions)}";

    internal static string DeviceNames(IReadOnlyList<ConnectedDevice> sessions) =>
        string.Join(", ", sessions.Select(device => device.Name));
}
