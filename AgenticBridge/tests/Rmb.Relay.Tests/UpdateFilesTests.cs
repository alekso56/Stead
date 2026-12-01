using System.Net;

namespace Rmb.Relay.Tests;

/// <summary>I9: the relay serves update files for the Host and Bridge, and nothing else. Contract M3c-C1 §6.</summary>
public sealed class UpdateFilesTests : IDisposable
{
    private readonly string _updates = Directory.CreateTempSubdirectory("rmb-relay-updates-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task T_I9_01_release_files_are_served_with_their_content_types()
    {
        Write("host", "releases.win.json", """{"Assets":[]}""");
        Write("host", "release-manifest.json", """{"payload":"","keyId":"","signature":""}""");
        Write("bridge", "RemoteMcpBridge-1.0.1-full.nupkg", "package");
        Write("host", "RemoteHelp-win-Setup.exe", "setup");
        await using var relay = Relay();
        using var client = relay.CreateClient();

        var feed = await client.GetAsync("/updates/host/releases.win.json", Ct);
        Assert.Equal(HttpStatusCode.OK, feed.StatusCode);
        Assert.Equal("application/json", feed.Content.Headers.ContentType?.MediaType);
        Assert.True(feed.Headers.CacheControl?.NoCache);
        Assert.Equal("""{"Assets":[]}""", await feed.Content.ReadAsStringAsync(Ct));

        var manifest = await client.GetAsync("/updates/host/release-manifest.json", Ct);
        Assert.Equal(HttpStatusCode.OK, manifest.StatusCode);
        Assert.True(manifest.Headers.CacheControl?.NoCache);

        var package = await client.GetAsync("/updates/bridge/RemoteMcpBridge-1.0.1-full.nupkg", Ct);
        Assert.Equal(HttpStatusCode.OK, package.StatusCode);
        Assert.Equal("application/octet-stream", package.Content.Headers.ContentType?.MediaType);
        Assert.Equal("package", await package.Content.ReadAsStringAsync(Ct));

        var setup = await client.GetAsync("/updates/host/RemoteHelp-win-Setup.exe", Ct);
        Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
    }

    [Theory]
    [InlineData("/updates/host/")]
    [InlineData("/updates/")]
    [InlineData("/updates/host/notes.txt")]
    [InlineData("/updates/other/releases.win.json")]
    [InlineData("/updates/host/missing.json")]
    [InlineData("/updates/host/..%2Fbridge%2Freleases.win.json")]
    [InlineData("/updates/host/sub/releases.win.json")]
    [InlineData("/updates/host/%2e%2e/secret.json")]
    public async Task T_I9_02_anything_else_is_not_found(string path)
    {
        Write("host", "notes.txt", "not a release file");
        Write("bridge", "releases.win.json", "{}");
        Write("host", Path.Combine("sub", "releases.win.json"), "{}");
        File.WriteAllText(Path.Combine(_updates, "secret.json"), "{}");
        await using var relay = Relay();
        using var client = relay.CreateClient();

        var response = await client.GetAsync(path, Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task T_I9_03_a_relay_without_an_updates_folder_still_runs()
    {
        await using var relay = new RelayHost(settings: new Dictionary<string, string>
        {
            ["RELAY_UPDATES_PATH"] = Path.Combine(_updates, "does-not-exist"),
        });
        using var client = relay.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/healthz", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/updates/host/releases.win.json", Ct)).StatusCode);
    }

    public void Dispose() => Directory.Delete(_updates, recursive: true);

    private RelayHost Relay() => new(settings: new Dictionary<string, string> { ["RELAY_UPDATES_PATH"] = _updates });

    private void Write(string product, string name, string text)
    {
        var path = Path.Combine(_updates, product, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
