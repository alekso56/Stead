namespace Rmb.Install;

/// <summary>What the update feed offers (M3c-C1 §2.2).</summary>
public sealed record OfferedRelease(string Version, string FileName, long Size);

/// <summary>Velopack seam (M3c-C1 §2.2).</summary>
public interface IUpdatePlatform
{
    bool IsInstalled { get; }

    string CurrentVersion { get; }

    Task<OfferedRelease?> CheckAsync(CancellationToken cancellationToken);

    /// <summary>Returns the full path of the downloaded package, the exact file ApplyAndRestart applies.</summary>
    Task<string> DownloadAsync(OfferedRelease release, CancellationToken cancellationToken);

    void ApplyAndRestart(OfferedRelease release, string[] restartArguments);
}

/// <summary>Fetches release-manifest.json from the one configured source (M3c-C1 §2.2).</summary>
public interface IManifestSource
{
    Task<byte[]> GetAsync(CancellationToken cancellationToken);
}

public enum UpdateStatusKind
{
    NotInstalled,
    UpToDate,
    Ready,
    Refused,
    Unavailable,
}

public sealed record UpdateStatus(UpdateStatusKind Kind, string? Version = null, string? Notes = null, string? Reason = null);

/// <summary>Shown once on the first start after an update (M3c-C1 §2.3).</summary>
public sealed record UpdatedNotice(string From, string To, string Notes);

