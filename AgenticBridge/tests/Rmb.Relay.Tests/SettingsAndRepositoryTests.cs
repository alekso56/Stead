using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Rmb.TestSupport;

namespace Rmb.Relay.Tests;

/// <summary>FS §5a / D5: relay domain from configuration; real env files never tracked. Contract M1-C1.</summary>
public sealed class SettingsAndRepositoryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task T_D5_01_health_reports_the_configured_public_host()
    {
        await using var relay = new RelayHost("relay.example.test");
        using var client = relay.CreateClient();

        var health = await client.GetFromJsonAsync<JsonObject>("/healthz", Ct);

        Assert.Equal("ok", health!["status"]!.GetValue<string>());
        Assert.Equal("relay.example.test", health["publicHost"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task T_D5_01_the_relay_refuses_to_start_without_a_public_host(string? publicHost)
    {
        await using var relay = new RelayHost(publicHost);

        var failure = Record.Exception(() => relay.CreateClient());

        Assert.NotNull(failure);
        Assert.Contains("RELAY_PUBLIC_HOST", AllMessages(failure));
    }

    [Theory]
    [InlineData("deploy/relay/.env")]
    [InlineData("build/client.env")]
    public void T_D5_02_real_env_files_are_ignored_by_git(string path)
    {
        Assert.Equal(0, GitCheckIgnore(path));
    }

    [Theory]
    [InlineData("deploy/relay/.env.example")]
    [InlineData("build/client.env.example")]
    public void T_D5_02_example_env_files_exist_and_are_not_ignored(string path)
    {
        Assert.True(File.Exists(Path.Combine(RepositoryPaths.Root, path)), path + " is missing");
        Assert.Equal(1, GitCheckIgnore(path));
    }

    private static int GitCheckIgnore(string path)
    {
        using var git = Process.Start(new ProcessStartInfo("git", ["check-ignore", "-q", path])
        {
            WorkingDirectory = RepositoryPaths.Root,
            UseShellExecute = false,
        })!;
        git.WaitForExit();
        return git.ExitCode;
    }

    private static string AllMessages(Exception exception)
    {
        var messages = new List<string>();
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            messages.Add(current.Message);
            if (current is AggregateException aggregate)
            {
                messages.AddRange(aggregate.InnerExceptions.Select(inner => inner.Message));
            }
        }

        return string.Join(" | ", messages);
    }
}
