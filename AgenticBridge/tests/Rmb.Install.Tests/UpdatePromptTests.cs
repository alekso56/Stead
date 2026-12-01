using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Time.Testing;
using Rmb.Install;

namespace Rmb.Install.Tests;

/// <summary>D2: the "update ready" card. Contract M3c-C1 §2.5.</summary>
public sealed class UpdatePromptTests : IDisposable
{
    private static readonly byte[] Package = Encoding.UTF8.GetBytes("pretend this is the 1.0.1 package");

    private readonly string _workspace = Directory.CreateTempSubdirectory("rmb-update-prompt-").FullName;
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));
    private readonly ECDsa _key = SigningTests.NewKey();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task T_D2_10_the_card_shows_only_when_an_update_is_ready()
    {
        var (coordinator, _) = Setup("Fixes the banner.");
        var prompt = new UpdatePromptViewModel(coordinator, ["--updated"]);
        Assert.False(prompt.IsVisible);

        await coordinator.CheckAsync(Ct);
        prompt.Refresh();

        Assert.True(prompt.IsVisible);
        Assert.Equal("An update is ready", prompt.Title);
        Assert.Equal("Version 1.0.1. Fixes the banner.", prompt.Body);
        Assert.Equal("Restart to update", prompt.RestartText);
        Assert.Equal("Later", prompt.LaterText);
        Assert.Equal(string.Empty, prompt.ErrorText);

        var (quiet, _) = Setup(string.Empty);
        await quiet.CheckAsync(Ct);
        var noNotes = new UpdatePromptViewModel(quiet, []);
        noNotes.Refresh();
        Assert.Equal("Version 1.0.1.", noNotes.Body);
    }

    [Fact]
    public async Task T_D2_11_later_hides_the_card_and_says_so()
    {
        var (coordinator, _) = Setup("Fixes the banner.");
        await coordinator.CheckAsync(Ct);
        var prompt = new UpdatePromptViewModel(coordinator, []);
        prompt.Refresh();
        var changed = new List<string?>();
        prompt.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        prompt.Later.Execute(null);

        Assert.False(prompt.IsVisible);
        Assert.Contains(nameof(UpdatePromptViewModel.IsVisible), changed);
        _clock.Advance(TimeSpan.FromHours(24));
        prompt.Refresh();
        Assert.True(prompt.IsVisible);
    }

    [Fact]
    public async Task T_D2_12_restart_applies_and_a_failed_check_is_explained()
    {
        var (coordinator, platform) = Setup("Fixes the banner.");
        await coordinator.CheckAsync(Ct);
        var prompt = new UpdatePromptViewModel(coordinator, ["--updated"]);
        prompt.Refresh();

        prompt.Restart.Execute(null);

        Assert.Equal(["--updated"], Assert.Single(platform.Applied));

        var (broken, brokenPlatform) = Setup("Fixes the banner.");
        await broken.CheckAsync(Ct);
        File.WriteAllBytes(brokenPlatform.LastDownload!, Encoding.UTF8.GetBytes("swapped after the check!!!!!!!!!!"));
        var failing = new UpdatePromptViewModel(broken, []);
        failing.Refresh();

        failing.Restart.Execute(null);

        Assert.Empty(brokenPlatform.Applied);
        Assert.Equal("The update could not be checked, so it was not installed. You can keep using this version.", failing.ErrorText);
        Assert.True(failing.IsVisible);
        failing.Later.Execute(null);
        Assert.Equal(string.Empty, failing.ErrorText);
        Assert.False(failing.IsVisible);
    }

    public void Dispose()
    {
        _key.Dispose();
        Directory.Delete(_workspace, recursive: true);
    }

    private (UpdateCoordinator Coordinator, Platform Platform) Setup(string notes)
    {
        var folder = Path.Combine(_workspace, Guid.NewGuid().ToString("N"));
        var platform = new Platform(Path.Combine(folder, "packages"));
        var manifest = new ReleaseManifest("bridge", "1.0.1", "RemoteMcpBridge-1.0.1-full.nupkg",
            Convert.ToHexStringLower(SHA256.HashData(Package)), Package.Length, notes, _clock.GetUtcNow());
        var coordinator = new UpdateCoordinator("bridge", SigningTests.PublicKey(_key), platform,
            new Source(ReleaseSigning.Sign(manifest, _key)), Path.Combine(folder, "state"), _clock, _ => { });
        return (coordinator, platform);
    }

    internal sealed class Platform(string packages) : IUpdatePlatform
    {
        public bool IsInstalled => true;

        public string CurrentVersion => "1.0.0";

        public string? LastDownload { get; private set; }

        public List<string[]> Applied { get; } = [];

        public Task<OfferedRelease?> CheckAsync(CancellationToken cancellationToken) =>
            Task.FromResult<OfferedRelease?>(new OfferedRelease("1.0.1", "RemoteMcpBridge-1.0.1-full.nupkg", Package.Length));

        public Task<string> DownloadAsync(OfferedRelease release, CancellationToken cancellationToken)
        {
            Directory.CreateDirectory(packages);
            LastDownload = Path.Combine(packages, release.FileName);
            File.WriteAllBytes(LastDownload, Package);
            return Task.FromResult(LastDownload);
        }

        public void ApplyAndRestart(OfferedRelease release, string[] restartArguments) => Applied.Add(restartArguments);
    }

    private sealed class Source(byte[] bytes) : IManifestSource
    {
        public Task<byte[]> GetAsync(CancellationToken cancellationToken) => Task.FromResult(bytes);
    }
}
