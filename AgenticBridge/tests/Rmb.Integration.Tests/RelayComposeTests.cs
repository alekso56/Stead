using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Rmb.TestSupport;

namespace Rmb.Integration.Tests;

/// <summary>
/// T-N5-01: the relay's Compose project starts on the remote Docker host and runs as a non-root user.
/// Compose contract (M1): service "relay"; variables RELAY_PUBLIC_HOST and RELAY_LAN_PORT (published
/// to container port 8080). Contract M1-C1. From M3d (contract M3d-C1 §3) the published port is LAN test mode:
/// compose.yaml plus compose.lan.yaml, with the unused token path set to /dev/null.
/// </summary>
public sealed class RelayComposeTests : IAsyncLifetime
{
    private const string Project = "rmb-relay-n5test";
    private const int LanPort = 18481;
    private const string PublicHost = "relay.compose.test";

    private readonly string _envFile = Path.Combine(Directory.CreateTempSubdirectory("rmb-compose-").FullName, "test.env");

    private static string ComposeFile => Path.Combine(RepositoryPaths.Root, "deploy", "relay", "compose.yaml");

    private static string LanComposeFile => Path.Combine(RepositoryPaths.Root, "deploy", "relay", "compose.lan.yaml");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var example = await File.ReadAllLinesAsync(Path.Combine(RepositoryPaths.Root, "deploy", "relay", ".env.example"), Ct);
        var overrides = new Dictionary<string, string>
        {
            ["RELAY_PUBLIC_HOST"] = PublicHost,
            ["RELAY_LAN_PORT"] = LanPort.ToString(),
            ["CLOUDFLARE_TUNNEL_TOKEN_FILE"] = "/dev/null",
            // Its own subnet, so the test can run while the production relay holds the default one (M3d-C1 §3).
            ["RELAY_INTERNAL_SUBNET"] = "172.30.219.0/28",
        };
        var lines = example
            .Where(line => !overrides.Keys.Any(key => line.StartsWith(key + "=", StringComparison.Ordinal)))
            .Concat(overrides.Select(pair => $"{pair.Key}={pair.Value}"));
        await File.WriteAllLinesAsync(_envFile, lines, Ct);
    }

    [Fact]
    public async Task T_N5_01_compose_starts_the_relay_healthy_and_not_as_root()
    {
        var up = await ComposeAsync("up", "-d", "--build", "--wait");
        Assert.True(up.ExitCode == 0, "compose up failed: " + up.Output);

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        var health = await http.GetFromJsonAsync<JsonObject>($"http://{DockerHost.Address}:{LanPort}/healthz", Ct);
        Assert.Equal("ok", health!["status"]!.GetValue<string>());
        Assert.Equal(PublicHost, health["publicHost"]!.GetValue<string>());

        var id = await ComposeAsync("ps", "-q", "relay");
        Assert.True(id.ExitCode == 0 && id.Output.Trim().Length > 0, "relay container not found: " + id.Output);
        var user = await DockerHost.RunAsync(RepositoryPaths.Root, Ct, "inspect", "-f", "{{.Config.User}}", id.Output.Trim());
        var configuredUser = user.Output.Trim();
        Assert.NotEqual(string.Empty, configuredUser);
        Assert.DoesNotContain(configuredUser.Split(':')[0], new[] { "root", "0" });
    }

    public async ValueTask DisposeAsync()
    {
        await ComposeAsync("down", "-v", "--rmi", "local");
        Directory.Delete(Path.GetDirectoryName(_envFile)!, recursive: true);
    }

    private Task<(int ExitCode, string Output)> ComposeAsync(params string[] arguments) =>
        DockerHost.RunAsync(
            RepositoryPaths.Root,
            CancellationToken.None,
            ["compose", "-f", ComposeFile, "-f", LanComposeFile, "-p", Project, "--env-file", _envFile, .. arguments]);
}
