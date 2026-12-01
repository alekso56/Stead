using Rmb.Host.Files;

namespace Rmb.Host;

/// <summary>Host settings file (09 §2; consent timeout from M2a-C1 §4.1; owner control from M2b-C1 §4.1).</summary>
public sealed record HostSettings(Uri RelayUrl, string DeviceName, string DataDirectory, string[] SharedFolders, int ConsentTimeoutSeconds = 120)
{
    public bool FilesWritable { get; init; }

    public bool TerminalEnabled { get; init; }

    /// <summary>Lets the AI add its own servers while Terminal is shared (M3f-C1 §4).</summary>
    public bool AiCanAddServers { get; init; }

    public Dictionary<string, string>? ServerPolicies { get; init; }

    public int ApprovalTimeoutSeconds { get; init; } = 120;

    public int IdleTimeoutSeconds { get; init; } = 28800;

    public int ActivityRetentionDays { get; init; } = 90;

    public int TerminalOutputLimitBytes { get; init; } = 65536;

    public int TerminalTimeoutSeconds { get; init; } = 300;

    /// <summary>Configured stdio and HTTP servers (M2c-C1 §1.1).</summary>
    public Rmb.Host.Servers.ConfiguredServer[] Servers { get; init; } = [];

    /// <summary>Folder used instead of the real user folders for discovery (M3a-C1 §3; tests).</summary>
    public string? DiscoveryProfile { get; init; }

    /// <summary>The Terminal's working folder when the AI names none (M3bG-C1 §1.1).</summary>
    public string DefaultTerminalDirectory() =>
        new SharedFolders(SharedFolders).Roots.FirstOrDefault() ?? Path.Combine(DataDirectory, "terminal");
}
