using System.Reflection;
using System.Text.Json;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;

namespace Rmb.Install;

/// <summary>Downloads full releases and hands verified packages to the installed Velopack updater.</summary>
public sealed class VelopackUpdatePlatform : IUpdatePlatform
{
    private readonly Uri _updateUrl;
    private readonly string _product;
    private readonly string _publicKey;
    private readonly string _stateDirectory;
    private readonly IVelopackLocator _locator;
    private readonly UpdateManager _manager;
    private VelopackAsset? _offeredAsset;

    public VelopackUpdatePlatform(Uri updateUrl, bool allowHttp, string product, string publicKey, string stateDirectory,
        IVelopackLocator? locator = null)
    {
        if (!updateUrl.IsAbsoluteUri || (updateUrl.Scheme != Uri.UriSchemeHttps && (!allowHttp || updateUrl.Scheme != Uri.UriSchemeHttp))
            || updateUrl.UserInfo.Length != 0 || updateUrl.Query.Length != 0 || updateUrl.Fragment.Length != 0)
        {
            throw new ReleaseVerificationException("source", "The configured update source is invalid.");
        }

        _updateUrl = new Uri(updateUrl.AbsoluteUri.TrimEnd('/') + "/");
        _product = product;
        _publicKey = publicKey;
        _stateDirectory = stateDirectory;
        _locator = locator ?? VelopackLocator.Current;
        _manager = new UpdateManager(CreateSource(CancellationToken.None), locator: _locator);
    }

    public bool IsInstalled => _manager.IsInstalled;

    public string CurrentVersion => _manager.CurrentVersion?.ToFullString() ?? string.Empty;

    public static VelopackUpdatePlatform? FromAssembly(Assembly assembly, string product, string stateDirectory)
    {
        var metadata = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().ToArray();
        string? Value(string key) => metadata.FirstOrDefault(attribute => attribute.Key == key)?.Value;

        var url = Value("UpdateUrl");
        var publicKey = Value("UpdatePublicKey");
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(publicKey))
        {
            return null;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var updateUrl))
        {
            throw new ReleaseVerificationException("source", "The configured update URL is invalid.");
        }

        return new VelopackUpdatePlatform(updateUrl, Value("UpdateAllowHttp") == "true", product, publicKey, stateDirectory);
    }

    public UpdateCoordinator CreateCoordinator(TimeProvider clock, Action<string> log) =>
        new(_product, _publicKey, this, new HttpManifestSource(_updateUrl, _updateUrl.Scheme == Uri.UriSchemeHttp),
            _stateDirectory, clock, log);

    public async Task<OfferedRelease?> CheckAsync(CancellationToken cancellationToken)
    {
        _offeredAsset = null;
        cancellationToken.ThrowIfCancellationRequested();
        var manager = new UpdateManager(CreateSource(cancellationToken), locator: _locator);
        var update = await manager.CheckForUpdatesAsync().ConfigureAwait(false);
        if (update?.TargetFullRelease is not { } asset)
        {
            return null;
        }

        VerifyFileName(asset.FileName);
        _offeredAsset = asset;
        return Describe(asset);
    }

    public async Task<string> DownloadAsync(OfferedRelease release, CancellationToken cancellationToken)
    {
        if (_offeredAsset is not { } asset || Describe(asset) != release)
        {
            throw new ReleaseVerificationException("file", "The full package was not offered by the update source.");
        }

        var path = PackagePath(asset);
        var partial = $"{path}.{Guid.NewGuid():N}.partial";
        try
        {
            // DownloadUpdatesAsync can extract and replace Update.exe before the signed SHA-256 is checked.
            // Download only the full release bytes here. The coordinator verifies them before authorizing apply.
            await CreateSource(cancellationToken).DownloadReleaseEntry(_locator.Log, asset, partial, _ => { }, cancellationToken)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(partial, path, overwrite: true);
            return path;
        }
        finally
        {
            File.Delete(partial);
        }
    }

    public void ApplyAndRestart(OfferedRelease release, string[] restartArguments)
    {
        VerifyFileName(release.FileName);
        if (!IsInstalled || !SemanticVersion.TryParse(release.Version, out var version) || version <= _manager.CurrentVersion)
        {
            throw new ReleaseVerificationException("version", "The package does not advance the installed version.");
        }

        var asset = new VelopackAsset
        {
            PackageId = _manager.AppId,
            Type = VelopackAssetType.Full,
            Version = version,
            FileName = release.FileName,
            Size = release.Size,
        };

        // Velopack 1.2.161 ApplyUpdatesAndRestart calls UpdateExe.Apply, which passes
        // --package <locator.PackagesDir>/<asset.FileName> if that file exists. Guard that
        // exact file so a missing path cannot make Update.exe select the latest cached package.
        var path = PackagePath(asset);
        using var package = OpenVerifiedPackage(path, release);
        _manager.ApplyUpdatesAndRestart(asset, restartArguments);
    }

    private FileStream OpenVerifiedPackage(string path, OfferedRelease release)
    {
        // The saved package path is outside the signed manifest. Bind the coordinator's
        // verified release to Velopack's actual path and verify that file under a read lock.
        using var pending = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(_stateDirectory, "pending-update.json")));
        var savedPath = pending.RootElement.GetProperty("package").GetString();
        var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(path, savedPath, pathComparison))
        {
            throw new ReleaseVerificationException("package", "The pending package path differs from the Velopack package path.");
        }

        var manifest = ReleaseSigning.Verify(pending.RootElement.GetProperty("manifest").GetBytesFromBase64(), _publicKey, _product);
        if (release != new OfferedRelease(manifest.Version, manifest.File, manifest.Size))
        {
            throw new ReleaseVerificationException("package", "The pending manifest does not describe the package to be applied.");
        }

        return ReleaseFiles.OpenVerifiedPackage(path, manifest);
    }

    private static OfferedRelease Describe(VelopackAsset asset) => new(asset.Version.ToFullString(), asset.FileName, asset.Size);

    private string PackagePath(VelopackAsset asset)
    {
        var directory = _locator.PackagesDir ?? throw new InvalidOperationException("Velopack has no installed package directory.");
        return Path.GetFullPath(Path.Combine(directory, asset.FileName));
    }

    private SimpleWebSource CreateSource(CancellationToken cancellationToken) =>
        new(_updateUrl, new ConfiguredSourceDownloader(_updateUrl, cancellationToken));

    private static void VerifyFileName(string? fileName)
    {
        if (string.IsNullOrEmpty(fileName) || !fileName.EndsWith(".nupkg", StringComparison.Ordinal)
            || fileName.StartsWith('.') || fileName.Contains("..", StringComparison.Ordinal)
            || fileName.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '_' or '-')))
        {
            throw new ReleaseVerificationException("file", "The update package file name is invalid.");
        }
    }

    private sealed class ConfiguredSourceDownloader(Uri updateUrl, CancellationToken cancellationToken) : IFileDownloader
    {
        private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };

        public async Task DownloadFile(string url, string targetFile, Action<int> progress, IDictionary<string, string>? headers,
            double timeout, CancellationToken cancelToken)
        {
            using var deadline = CreateDeadline(timeout, cancelToken);
            using var response = await GetAsync(url, deadline.Token).ConfigureAwait(false);
            await using var output = new FileStream(targetFile, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            await response.Content.CopyToAsync(output, deadline.Token).ConfigureAwait(false);
            progress(100);
        }

        public async Task<byte[]> DownloadBytes(string url, IDictionary<string, string>? headers, double timeout)
        {
            using var deadline = CreateDeadline(timeout);
            using var response = await GetAsync(url, deadline.Token).ConfigureAwait(false);
            return await response.Content.ReadAsByteArrayAsync(deadline.Token).ConfigureAwait(false);
        }

        public async Task<string> DownloadString(string url, IDictionary<string, string>? headers, double timeout)
        {
            using var deadline = CreateDeadline(timeout);
            using var response = await GetAsync(url, deadline.Token).ConfigureAwait(false);
            return await response.Content.ReadAsStringAsync(deadline.Token).ConfigureAwait(false);
        }

        private CancellationTokenSource CreateDeadline(double timeout, CancellationToken cancelToken = default)
        {
            var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, cancelToken);
            deadline.CancelAfter(TimeSpan.FromMinutes(timeout));
            return deadline;
        }

        private async Task<HttpResponseMessage> GetAsync(string url, CancellationToken token)
        {
            var requested = new Uri(url, UriKind.Absolute);
            if (requested.Scheme != updateUrl.Scheme || requested.IdnHost != updateUrl.IdnHost
                || requested.Port != updateUrl.Port || requested.UserInfo.Length != 0 || !updateUrl.IsBaseOf(requested))
            {
                throw new ReleaseVerificationException("source", "The update request left the configured update folder.");
            }

            // The feed is static. Drop SimpleWebSource's OS, architecture and installed-version query.
            var target = new UriBuilder(requested) { Query = string.Empty, Fragment = string.Empty }.Uri;
            var response = await Client.GetAsync(target, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if ((int)response.StatusCode is >= 300 and < 400)
            {
                response.Dispose();
                throw new ReleaseVerificationException("source", "The update source attempted a redirect.");
            }

            if (!response.IsSuccessStatusCode)
            {
                var status = response.StatusCode;
                response.Dispose();
                throw new HttpRequestException($"The update source returned HTTP {(int)status}.", null, status);
            }

            return response;
        }
    }
}
