using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Time.Testing;
using Rmb.Install;

namespace Rmb.Install.Tests;

/// <summary>S10 and D2: an update is applied only when the signed manifest lists its exact package. Contract M3c-C1 §2.2, §2.3.</summary>
public sealed class UpdateCoordinatorTests : IDisposable
{
    private const string FileName = "RemoteHelp-1.0.1-full.nupkg";
    private static readonly byte[] Package = Encoding.UTF8.GetBytes("pretend this is the 1.0.1 package");

    private readonly string _workspace = Directory.CreateTempSubdirectory("rmb-updates-").FullName;
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));
    private readonly ECDsa _key = SigningTests.NewKey();
    private readonly List<string> _log = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string State => Path.Combine(_workspace, "state");

    [Fact]
    public async Task T_S10_10_not_installed_or_nothing_offered_downloads_nothing()
    {
        var notInstalled = new FakePlatform(Path.Combine(_workspace, "packages")) { IsInstalled = false, Offer = Offer() };
        Assert.Equal(UpdateStatusKind.NotInstalled, (await Coordinator(notInstalled, Signed()).CheckAsync(Ct)).Kind);

        var upToDate = new FakePlatform(Path.Combine(_workspace, "packages")) { Offer = null };
        Assert.Equal(UpdateStatusKind.UpToDate, (await Coordinator(upToDate, Signed()).CheckAsync(Ct)).Kind);

        Assert.Equal(0, notInstalled.Downloads + upToDate.Downloads);
    }

    [Fact]
    public async Task T_S10_11_a_correctly_signed_update_is_downloaded_checked_and_offered()
    {
        var platform = Platform();
        var coordinator = Coordinator(platform, Signed());

        var status = await coordinator.CheckAsync(Ct);

        Assert.Equal(new UpdateStatus(UpdateStatusKind.Ready, "1.0.1", "Fixes the banner."), status);
        Assert.Equal(status, coordinator.Status);
        Assert.Equal(1, platform.Downloads);
        Assert.Empty(platform.Applied);
        Assert.True(File.Exists(Path.Combine(State, "pending-update.json")));
        Assert.Contains("UPDATE READY 1.0.1", _log);
    }

    [Fact]
    public async Task T_S10_12_a_manifest_not_signed_by_the_project_key_is_refused_before_downloading()
    {
        using var other = SigningTests.NewKey();
        var platform = Platform();

        var status = await Coordinator(platform, ReleaseSigning.Sign(Manifest(), other)).CheckAsync(Ct);

        Assert.Equal(UpdateStatusKind.Refused, status.Kind);
        Assert.Equal("key", status.Reason);
        Assert.Equal(0, platform.Downloads);
        Assert.Contains("UPDATE REFUSED key", _log);

        var json = JsonNode.Parse(Signed())!;
        var payload = Encoding.UTF8.GetString(Convert.FromBase64String(json["payload"]!.GetValue<string>()));
        json["payload"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(payload.Replace("Fixes", "Breaks", StringComparison.Ordinal)));
        var tampered = await Coordinator(platform, Encoding.UTF8.GetBytes(json.ToJsonString())).CheckAsync(Ct);

        Assert.Equal("signature", tampered.Reason);
        Assert.Equal(0, platform.Downloads);
        Assert.Empty(platform.Applied);
    }

    [Fact]
    public async Task T_S10_13_a_package_that_does_not_match_the_manifest_is_deleted_and_never_applied()
    {
        var platform = Platform();
        platform.PackageBytes = Encoding.UTF8.GetBytes("pretend this is the 1.0.1 packagf");

        var status = await Coordinator(platform, Signed()).CheckAsync(Ct);

        Assert.Equal(UpdateStatusKind.Refused, status.Kind);
        Assert.Equal("package", status.Reason);
        Assert.False(File.Exists(platform.LastDownload));
        Assert.False(File.Exists(Path.Combine(State, "pending-update.json")));
        Assert.Empty(platform.Applied);
        Assert.Contains("UPDATE REFUSED package", _log);
    }

    [Theory]
    [InlineData("1.0.1", "1.0.2", "1.0.0")] // manifest is for another version than offered
    [InlineData("1.0.0", "1.0.0", "1.0.0")] // not newer than what runs
    [InlineData("0.9.0", "0.9.0", "1.0.0")] // older
    [InlineData("1.0.9", "1.0.9", "1.0.10")] // SemVer, not string order
    public async Task T_S10_14_versions_must_match_and_be_newer(string offered, string signed, string current)
    {
        var platform = Platform();
        platform.CurrentVersion = current;
        platform.Offer = new OfferedRelease(offered, FileName, Package.Length);

        var status = await Coordinator(platform, Signed(Manifest() with { Version = signed })).CheckAsync(Ct);

        Assert.Equal(UpdateStatusKind.Refused, status.Kind);
        Assert.Equal("version", status.Reason);
        Assert.Equal(0, platform.Downloads);
    }

    [Fact]
    public async Task T_S10_15_file_name_and_size_must_match_the_offer()
    {
        var platform = Platform();
        platform.Offer = new OfferedRelease("1.0.1", "RemoteHelp-1.0.1-other.nupkg", Package.Length);
        Assert.Equal("file", (await Coordinator(platform, Signed()).CheckAsync(Ct)).Reason);

        platform.Offer = new OfferedRelease("1.0.1", FileName, Package.Length + 1);
        Assert.Equal("file", (await Coordinator(platform, Signed()).CheckAsync(Ct)).Reason);
        Assert.Equal(0, platform.Downloads);
    }

    [Fact]
    public async Task T_S10_16_apply_checks_the_package_again_and_records_the_update()
    {
        var platform = Platform();
        var coordinator = Coordinator(platform, Signed());
        await coordinator.CheckAsync(Ct);
        File.WriteAllBytes(platform.LastDownload!, Encoding.UTF8.GetBytes("swapped after the check!!!!!!!!!!"));

        Assert.False(coordinator.Apply(["--updated"]));
        Assert.Empty(platform.Applied);
        Assert.False(File.Exists(platform.LastDownload));
        Assert.False(File.Exists(Path.Combine(State, "pending-update.json")));
        Assert.Contains("UPDATE REFUSED package", _log);

        var fresh = Platform();
        var good = Coordinator(fresh, Signed());
        await good.CheckAsync(Ct);

        Assert.True(good.Apply(["--updated"]));
        var (release, arguments) = Assert.Single(fresh.Applied);
        Assert.Equal(new OfferedRelease("1.0.1", FileName, Package.Length), release);
        Assert.Equal(["--updated"], arguments);
        Assert.Contains("UPDATE APPLYING 1.0.1", _log);
        var record = JsonNode.Parse(File.ReadAllText(Path.Combine(State, "updated-from.json")))!;
        Assert.Equal("1.0.0", record["from"]!.GetValue<string>());
        Assert.Equal("1.0.1", record["to"]!.GetValue<string>());
        Assert.Equal("Fixes the banner.", record["notes"]!.GetValue<string>());
    }

    [Fact]
    public async Task T_S10_17_an_unreachable_source_is_reported_without_throwing()
    {
        var platform = Platform();

        var unavailable = await Coordinator(platform, new ThrowingSource(new UpdateUnavailableException("404"))).CheckAsync(Ct);
        var network = await Coordinator(platform, new ThrowingSource(new HttpRequestException("no route"))).CheckAsync(Ct);
        var refused = await Coordinator(platform, new ThrowingSource(new ReleaseVerificationException("source", "redirect"))).CheckAsync(Ct);

        Assert.Equal(UpdateStatusKind.Unavailable, unavailable.Kind);
        Assert.Equal(UpdateStatusKind.Unavailable, network.Kind);
        Assert.Equal(new UpdateStatus(UpdateStatusKind.Refused, Reason: "source"), refused);
        Assert.Contains("UPDATE UNAVAILABLE", _log);
        Assert.Equal(0, platform.Downloads);
    }

    [Fact]
    public async Task T_S10_18_the_http_source_takes_only_the_configured_https_manifest()
    {
        var manifest = Signed();
        var handler = new FakeHandler(request => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(manifest) });
        var https = new HttpManifestSource(new Uri("https://relay.example.org/updates/host/"), allowHttp: false, handler);

        Assert.Equal(manifest, await https.GetAsync(Ct));
        Assert.Equal(new Uri("https://relay.example.org/updates/host/release-manifest.json"), Assert.Single(handler.Requests));

        var plain = new HttpManifestSource(new Uri("http://192.168.1.20:18480/updates/host/"), allowHttp: false, handler);
        Assert.Equal("source", (await Assert.ThrowsAsync<ReleaseVerificationException>(() => plain.GetAsync(Ct))).Reason);
        var allowed = new HttpManifestSource(new Uri("http://192.168.1.20:18480/updates/host/"), allowHttp: true, handler);
        Assert.Equal(manifest, await allowed.GetAsync(Ct));

        var redirect = new HttpManifestSource(new Uri("https://relay.example.org/updates/host/"), false, new FakeHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.Location = new Uri("https://elsewhere.example.com/release-manifest.json");
            return response;
        }));
        Assert.Equal("source", (await Assert.ThrowsAsync<ReleaseVerificationException>(() => redirect.GetAsync(Ct))).Reason);

        var missing = new HttpManifestSource(new Uri("https://relay.example.org/updates/host/"), false,
            new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        await Assert.ThrowsAsync<UpdateUnavailableException>(() => missing.GetAsync(Ct));

        var huge = new HttpManifestSource(new Uri("https://relay.example.org/updates/host/"), false,
            new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[64 * 1024 + 1]) }));
        Assert.Equal("format", (await Assert.ThrowsAsync<ReleaseVerificationException>(() => huge.GetAsync(Ct))).Reason);
    }

    [Fact]
    public async Task T_D2_01_later_hides_the_prompt_for_a_day()
    {
        var coordinator = Coordinator(Platform(), Signed());
        Assert.False(coordinator.ShouldPrompt);
        await coordinator.CheckAsync(Ct);
        Assert.True(coordinator.ShouldPrompt);

        coordinator.Postpone();
        Assert.False(coordinator.ShouldPrompt);
        _clock.Advance(TimeSpan.FromHours(24) - TimeSpan.FromSeconds(1));
        Assert.False(coordinator.ShouldPrompt);
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(coordinator.ShouldPrompt);
    }

    [Fact]
    public async Task T_D2_02_a_postponed_update_installs_at_the_next_start_after_checking_it_again()
    {
        var platform = Platform();
        await Coordinator(platform, Signed()).CheckAsync(Ct);

        var nextStart = Coordinator(platform, new ThrowingSource(new HttpRequestException("offline")));
        Assert.True(nextStart.ApplyPendingAtStart(["--updated"]));
        Assert.Equal("1.0.1", Assert.Single(platform.Applied).Release.Version);

        var nothingPending = new UpdateCoordinator("host", SigningTests.PublicKey(_key), Platform(), new BytesSource(Signed()),
            Path.Combine(_workspace, "empty-state"), _clock, _log.Add);
        Assert.False(nothingPending.ApplyPendingAtStart([]));
    }

    [Fact]
    public async Task T_D2_03_a_stale_or_changed_pending_update_is_not_applied_at_start()
    {
        var platform = Platform();
        await Coordinator(platform, Signed()).CheckAsync(Ct);
        platform.CurrentVersion = "1.0.1";

        Assert.False(Coordinator(platform, Signed()).ApplyPendingAtStart([]));
        Assert.False(File.Exists(Path.Combine(State, "pending-update.json")));

        var changed = Platform();
        await Coordinator(changed, Signed()).CheckAsync(Ct);
        File.WriteAllBytes(changed.LastDownload!, Encoding.UTF8.GetBytes("swapped while the PC was off!!!!!"));

        Assert.False(Coordinator(changed, Signed()).ApplyPendingAtStart([]));
        Assert.Empty(platform.Applied);
        Assert.Empty(changed.Applied);
        Assert.Contains("UPDATE REFUSED package", _log);
    }

    [Fact]
    public async Task T_D2_04_the_owner_is_told_once_what_changed()
    {
        var platform = Platform();
        var coordinator = Coordinator(platform, Signed());
        await coordinator.CheckAsync(Ct);
        Assert.True(coordinator.Apply([]));

        Assert.Null(UpdateCoordinator.TakeUpdatedNotice(Path.Combine(_workspace, "elsewhere"), "1.0.1"));
        Assert.Equal(new UpdatedNotice("1.0.0", "1.0.1", "Fixes the banner."), UpdateCoordinator.TakeUpdatedNotice(State, "1.0.1"));
        Assert.Null(UpdateCoordinator.TakeUpdatedNotice(State, "1.0.1"));

        var failed = Platform();
        var again = Coordinator(failed, Signed());
        await again.CheckAsync(Ct);
        Assert.True(again.Apply([]));
        Assert.Null(UpdateCoordinator.TakeUpdatedNotice(State, "1.0.0"));
        Assert.False(File.Exists(Path.Combine(State, "updated-from.json")));
    }

    public void Dispose()
    {
        _key.Dispose();
        Directory.Delete(_workspace, recursive: true);
    }

    private FakePlatform Platform() => new(Path.Combine(_workspace, "packages-" + Guid.NewGuid().ToString("N")))
    {
        Offer = Offer(),
        PackageBytes = Package,
    };

    private static OfferedRelease Offer() => new("1.0.1", FileName, Package.Length);

    private static ReleaseManifest Manifest() =>
        new("host", "1.0.1", FileName, Convert.ToHexStringLower(SHA256.HashData(Package)), Package.Length, "Fixes the banner.",
            new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));

    private byte[] Signed(ReleaseManifest? manifest = null) => ReleaseSigning.Sign(manifest ?? Manifest(), _key);

    private UpdateCoordinator Coordinator(IUpdatePlatform platform, byte[] manifest) =>
        Coordinator(platform, new BytesSource(manifest));

    private UpdateCoordinator Coordinator(IUpdatePlatform platform, IManifestSource source) =>
        new("host", SigningTests.PublicKey(_key), platform, source, State, _clock, _log.Add);

    private sealed class FakePlatform(string packages) : IUpdatePlatform
    {
        public bool IsInstalled { get; set; } = true;

        public string CurrentVersion { get; set; } = "1.0.0";

        public OfferedRelease? Offer { get; set; }

        public byte[] PackageBytes { get; set; } = [];

        public int Downloads { get; private set; }

        public string? LastDownload { get; private set; }

        public List<(OfferedRelease Release, string[] Arguments)> Applied { get; } = [];

        public Task<OfferedRelease?> CheckAsync(CancellationToken cancellationToken) => Task.FromResult(Offer);

        public Task<string> DownloadAsync(OfferedRelease release, CancellationToken cancellationToken)
        {
            Downloads++;
            Directory.CreateDirectory(packages);
            LastDownload = Path.Combine(packages, release.FileName);
            File.WriteAllBytes(LastDownload, PackageBytes);
            return Task.FromResult(LastDownload);
        }

        public void ApplyAndRestart(OfferedRelease release, string[] restartArguments) => Applied.Add((release, restartArguments));
    }

    private sealed class BytesSource(byte[] bytes) : IManifestSource
    {
        public Task<byte[]> GetAsync(CancellationToken cancellationToken) => Task.FromResult(bytes);
    }

    private sealed class ThrowingSource(Exception exception) : IManifestSource
    {
        public Task<byte[]> GetAsync(CancellationToken cancellationToken) => Task.FromException<byte[]>(exception);
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request));
        }
    }
}
