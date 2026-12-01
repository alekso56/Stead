using System.Text.Json;

namespace Rmb.Install;

/// <summary>Checks, verifies, downloads, postpones and applies releases (M3c-C1 §2.3).</summary>
public sealed class UpdateCoordinator(string product, string publicKey, IUpdatePlatform platform, IManifestSource manifests,
    string stateDirectory, TimeProvider clock, Action<string> log)
{
    private const string PendingFileName = "pending-update.json";
    private const string NoticeFileName = "updated-from.json";
    private static readonly TimeSpan Postponement = TimeSpan.FromHours(24);
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly SemaphoreSlim _operation = new(1);
    private volatile UpdateStatus _status = new(UpdateStatusKind.NotInstalled);
    private long _promptAfterUtcTicks;
    private string? _readyPackage;
    private OfferedRelease? _readyRelease;

    private string PendingPath => Path.Combine(stateDirectory, PendingFileName);
    private string NoticePath => Path.Combine(stateDirectory, NoticeFileName);

    public UpdateStatus Status => _status;

    public bool ShouldPrompt =>
        Status.Kind == UpdateStatusKind.Ready && clock.GetUtcNow().UtcTicks >= Interlocked.Read(ref _promptAfterUtcTicks);

    public async Task<UpdateStatus> CheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            log("UPDATE UNAVAILABLE");
            return new UpdateStatus(UpdateStatusKind.Unavailable);
        }

        try
        {
            if (!platform.IsInstalled)
            {
                return SetStatus(UpdateStatusKind.NotInstalled);
            }

            var release = await platform.CheckAsync(cancellationToken).ConfigureAwait(false);
            if (release is null)
            {
                return SetStatus(UpdateStatusKind.UpToDate);
            }

            var signed = (await manifests.GetAsync(cancellationToken).ConfigureAwait(false)).ToArray();
            var manifest = ReleaseSigning.Verify(signed, publicKey, product);
            VerifyOffer(manifest, release, platform.CurrentVersion);

            var download = await platform.DownloadAsync(release, cancellationToken).ConfigureAwait(false);
            var package = VerifyPackagePath(download, release);
            try
            {
                using var verified = ReleaseFiles.OpenVerifiedPackage(package, manifest);
                Directory.CreateDirectory(stateDirectory);
                ReleaseFiles.WriteAtomically(PendingPath,
                    JsonSerializer.SerializeToUtf8Bytes(new PendingUpdate(signed, package), ReleaseFiles.JsonOptions));
            }
            catch (ReleaseVerificationException)
            {
                TryDelete(package);
                throw;
            }

            _readyPackage = package;
            _readyRelease = release;
            log($"UPDATE READY {manifest.Version}");
            return _status = new UpdateStatus(UpdateStatusKind.Ready, manifest.Version, manifest.Notes);
        }
        catch (ReleaseVerificationException exception)
        {
            return Refuse(exception.Reason);
        }
        catch (Exception)
        {
            // A platform, source or storage failure leaves the installed version running.
            return Unavailable();
        }
        finally
        {
            _operation.Release();
        }
    }

    public bool Apply(string[] restartArguments) => ApplyUpdate(restartArguments, atStart: false);

    public bool ApplyPendingAtStart(string[] restartArguments) => ApplyUpdate(restartArguments, atStart: true);

    public void Postpone() =>
        Interlocked.Exchange(ref _promptAfterUtcTicks, clock.GetUtcNow().Add(Postponement).UtcTicks);

    public static UpdatedNotice? TakeUpdatedNotice(string stateDirectory, string currentVersion)
    {
        var path = Path.Combine(stateDirectory, NoticeFileName);
        var claimedPath = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            // Claim the notice before reading so only one caller can take it.
            File.Move(path, claimedPath);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        try
        {
            var notice = JsonSerializer.Deserialize<UpdatedNotice>(File.ReadAllBytes(claimedPath), ReleaseFiles.JsonOptions);
            return notice is { From: not null, Notes: not null } && notice.To == currentVersion ? notice : null;
        }
        catch (JsonException)
        {
            return null;
        }
        finally
        {
            File.Delete(claimedPath);
        }
    }

    private bool ApplyUpdate(string[] restartArguments, bool atStart)
    {
        // The UI must not block while a scheduled check is downloading a package.
        if (!_operation.Wait(0))
        {
            return false;
        }

        var packageToDelete = atStart ? null : _readyPackage;
        try
        {
            if (!atStart && Status.Kind != UpdateStatusKind.Ready)
            {
                return false;
            }

            var pending = ReadPending();
            if (pending is null && atStart)
            {
                return false;
            }
            if (pending is not { Manifest: not null, Package: not null })
            {
                throw InvalidPending();
            }

            var manifest = ReleaseSigning.Verify(pending.Manifest, publicKey, product);
            var release = _readyRelease ?? new OfferedRelease(manifest.Version, manifest.File, manifest.Size);
            var currentVersion = platform.CurrentVersion;
            if (atStart && CompareVersion(manifest.Version, currentVersion) <= 0)
            {
                TryDelete(PendingPath);
                SetStatus(UpdateStatusKind.UpToDate);
                return false;
            }

            VerifyOffer(manifest, release, currentVersion);
            var package = VerifyPackagePath(pending.Package, release);
            if (!atStart && !string.Equals(package, _readyPackage, PathComparison))
            {
                throw InvalidPackagePath();
            }
            packageToDelete = package;

            using var verified = ReleaseFiles.OpenVerifiedPackage(package, manifest);
            var notice = new UpdatedNotice(currentVersion, manifest.Version, manifest.Notes);
            ReleaseFiles.WriteAtomically(NoticePath, JsonSerializer.SerializeToUtf8Bytes(notice, ReleaseFiles.JsonOptions));
            log($"UPDATE APPLYING {manifest.Version}");
            try
            {
                platform.ApplyAndRestart(release, restartArguments);
            }
            catch
            {
                TryDelete(NoticePath);
                throw;
            }

            SetStatus(UpdateStatusKind.UpToDate);
            return true;
        }
        catch (ReleaseVerificationException exception)
        {
            Refuse(exception.Reason);
            TryDelete(PendingPath);
            if (packageToDelete is not null)
            {
                TryDelete(packageToDelete);
            }
            return false;
        }
        catch (Exception)
        {
            Unavailable();
            return false;
        }
        finally
        {
            _operation.Release();
        }
    }

    private PendingUpdate? ReadPending()
    {
        try
        {
            return JsonSerializer.Deserialize<PendingUpdate>(File.ReadAllBytes(PendingPath), ReleaseFiles.JsonOptions)
                ?? throw InvalidPending();
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (JsonException)
        {
            throw InvalidPending();
        }
    }

    private static void VerifyOffer(ReleaseManifest manifest, OfferedRelease release, string currentVersion)
    {
        if (manifest.Version != release.Version || CompareVersion(manifest.Version, currentVersion) <= 0)
        {
            throw new ReleaseVerificationException("version", "The signed release version does not match a newer offer.");
        }
        if (manifest.File != release.FileName || manifest.Size != release.Size)
        {
            throw new ReleaseVerificationException("file", "The offered package does not match the signed file name and size.");
        }
    }

    private static int CompareVersion(string version, string currentVersion)
    {
        if (!ReleaseVersion.TryParse(version, out var release) || !ReleaseVersion.TryParse(currentVersion, out var current))
        {
            throw new ReleaseVerificationException("version", "The update or installed version is invalid.");
        }
        return release.CompareTo(current);
    }

    private static string VerifyPackagePath(string path, OfferedRelease release)
    {
        if (!Path.IsPathFullyQualified(path) || !string.Equals(Path.GetFileName(path), release.FileName, PathComparison))
        {
            throw InvalidPackagePath();
        }

        try
        {
            return Path.GetFullPath(path);
        }
        catch (ArgumentException)
        {
            throw InvalidPackagePath();
        }
    }

    private UpdateStatus SetStatus(UpdateStatusKind kind, string? reason = null)
    {
        _readyRelease = null;
        _readyPackage = null;
        return _status = new UpdateStatus(kind, Reason: reason);
    }

    private UpdateStatus Refuse(string reason)
    {
        log($"UPDATE REFUSED {reason}");
        return SetStatus(UpdateStatusKind.Refused, reason);
    }

    private UpdateStatus Unavailable()
    {
        log("UPDATE UNAVAILABLE");
        return SetStatus(UpdateStatusKind.Unavailable);
    }

    private void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (DirectoryNotFoundException)
        {
            // The file is already absent.
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            log("UPDATE UNAVAILABLE");
        }
    }

    private static ReleaseVerificationException InvalidPending() => new("format", "The pending update record is invalid.");

    private static ReleaseVerificationException InvalidPackagePath() =>
        new("package", "The pending package path does not identify the downloaded release.");

    private sealed record PendingUpdate(byte[] Manifest, string Package);
}
