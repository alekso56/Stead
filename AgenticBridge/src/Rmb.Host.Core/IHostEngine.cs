using Rmb.Host.Control;
using Rmb.RelayClient;

namespace Rmb.Host.Core;

public sealed record ConnectedDevice(string DeviceId, string Name);

/// <summary>The AI of a connected device waits for the owner until this local time (M3l-C1 §2).</summary>
public sealed record ChatWait(string DeviceId, DateTimeOffset Until);

public sealed record SharedItem(string Name, string Kind, string Description, string? NotAvailableReason)
{
    /// <summary>"" for built-in, "settings", "owner" or "ai" (M3f-C1 §3.4).</summary>
    public string Origin { get; init; } = string.Empty;

    /// <summary>The device whose AI added the server; null otherwise (M3f-C1 §3.4).</summary>
    public string? AddedBy { get; init; }
}

public sealed record DiscoveredItem(string Id, string Name, IReadOnlyList<string> Sources, bool Shared, string? NotShareableReason);

/// <summary>Immutable state of the Host for the screens (M3b-C1 §1).</summary>
public sealed record HostSnapshot(
    bool RelayOnline, bool SharingPaused, IReadOnlyList<ConnectedDevice> Sessions, PairingCode? Code,
    IReadOnlyList<SharedItem> Shared, IReadOnlyList<DiscoveredItem> Discovered, int PendingApprovals, bool PairingRequestOpen,
    IReadOnlyList<ApprovalRule> Rules)
{
    /// <summary>Terminal is shared and the owner lets the AI add servers (M3f-C1 §3.4).</summary>
    public bool AiCanAddServers { get; init; }

    /// <summary>"Run commands without asking" is on, for this connection or until the owner turns it off (M3g-C1 §2.1).</summary>
    public bool RunWithoutAsking { get; init; }

    /// <summary>"Keep it on until I turn it off": what it covers; null while it is off (M3n-C1 §2.4).</summary>
    public UnattendedMode? Unattended { get; init; }

    /// <summary>Shared servers that the settings file sets to always allow (M3n-C1 §2.4).</summary>
    public IReadOnlyList<string> AlwaysAllowed { get; init; } = [];

    /// <summary>Connected devices whose session has chat (M3j-C1 §6.1).</summary>
    public IReadOnlyList<string> ChatDevices { get; init; } = [];

    /// <summary>Every paired device, connected or not (M3j-C1 §6.1).</summary>
    public IReadOnlyList<ConnectedDevice> PairedDevices { get; init; } = [];

    /// <summary>A shared server is named "chat", so chat is off (M3j-C1 §6.1).</summary>
    public bool ChatNameTaken { get; init; }

    /// <summary>Connected devices whose AI waits for the owner now, in session order (M3l-C1 §2).</summary>
    public IReadOnlyList<ChatWait> ChatWaits { get; init; } = [];
}

/// <summary>The result of the owner sending a chat message or answer (M3j-C1 §6.1).</summary>
public sealed record ChatSendResult(bool Sent, string? Problem, string? EntryId = null);

public sealed record PairingRequest(string DeviceId, string DeviceName, string Number);

/// <summary>The owner's prompts: console lines in Rmb.Host.exe, dialogs in the WPF app.</summary>
public interface IHostPrompts
{
    Task<bool> AskPairingAsync(PairingRequest request, CancellationToken cancellationToken);

    Task<ApprovalDecision> AskApprovalAsync(ApprovalRequest request, CancellationToken cancellationToken);
}

/// <summary>What the screens need from the Host engine (M3b-C1 §1).</summary>
public interface IHostEngine
{
    HostSnapshot Current { get; }

    event Action<HostSnapshot>? Changed;

    Task<PairingCode> CreatePairingCodeAsync(CancellationToken cancellationToken);

    Task PauseAsync();

    void Resume();

    Task RemoveDeviceAsync(string deviceId);

    /// <summary>Runs discovery again (M3b-C2; the Home screen's Scan again).</summary>
    Rmb.Host.Discovery.DiscoveryResult Scan();

    void Share(string id);

    void Unshare(string id);

    int ExportActivity(string path);

    IReadOnlyList<ActivityEntry> ReadActivity();

    /// <summary>Removes an "Always allow" rule (M3bF-C1 §2.4).</summary>
    void RemoveRule(string id);

    /// <summary>The owner adds a server (M3f-C1 §3.3).</summary>
    ServerChangeResult AddServer(ServerDraft draft) => throw new NotSupportedException();

    /// <summary>The owner changes any added server (M3f-C1 §3.3).</summary>
    ServerChangeResult ChangeServer(string name, ServerDraft draft) => throw new NotSupportedException();

    /// <summary>The owner removes any added server (M3f-C1 §3.3).</summary>
    ServerChangeResult RemoveServer(string name) => throw new NotSupportedException();

    /// <summary>An added server's values for the owner's Edit window; null if there is no added server of that name.</summary>
    ServerDraft? GetServerDraft(string name) => throw new NotSupportedException();

    /// <summary>Turns "Run commands without asking" on for this connection, or off altogether; returns the state afterwards.</summary>
    bool SetRunWithoutAsking(bool on) => throw new NotSupportedException();

    /// <summary>Keeps it on until the owner turns it off, for the devices paired now and the named servers (M3n-C1 §2.3).
    /// False when Terminal isn't shared or the state can't be saved.</summary>
    bool KeepRunningWithoutAsking(IReadOnlyList<string> servers) => throw new NotSupportedException();

    /// <summary>Covers a device that was paired later (M3n-C1 §2.3).</summary>
    void IncludeUnattended(string deviceId) => throw new NotSupportedException();

    /// <summary>A device's stored chat, oldest first, with current states (M3j-C1 §6.1).</summary>
    IReadOnlyList<Rmb.Tunnel.ChatEntry> ReadChat(string deviceId) => throw new NotSupportedException();

    /// <summary>Reads a picture an AI message names, only from the folders shared now (M3o-C3 §2.2).</summary>
    Task<Rmb.Host.Files.SharedImage> ReadChatPictureAsync(string path, CancellationToken cancellationToken) => throw new NotSupportedException();

    /// <summary>The owner sends a message to a device's AI (M3j-C1 §6.1).</summary>
    ChatSendResult SendChat(string deviceId, string text) => throw new NotSupportedException();

    /// <summary>The owner answers an open question (M3j-C1 §6.1).</summary>
    ChatSendResult AnswerChat(string deviceId, string questionId, string text) => throw new NotSupportedException();

    /// <summary>A chat entry of a device is new or changed (M3j-C1 §6.1).</summary>
    event Action<ConnectedDevice, Rmb.Tunnel.ChatEntry>? ChatChanged
    {
        add { }
        remove { }
    }
}