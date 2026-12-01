using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Rmb.TestSupport;

namespace Rmb.Integration.Tests;

/// <summary>R6, R12, R13, R15, N6, S13, S16 through the whole chain with configured servers. Contract M2c-C1.</summary>
[Collection(RelayCollection.Name)]
public sealed class PassThroughEndToEndTests(RelayContainer relay) : IAsyncLifetime
{
    private const string PlantedKey = "sk-PlantedConfigKey0123456789abcdef";
    private const string PlantedArgument = "--token=PlantedArgumentValue77";
    private static readonly TimeSpan Wait = TestChain.StartupTimeout;

    private readonly List<TestChain> _chains = [];
    private readonly List<Process> _started = [];
    private readonly string _files = Directory.CreateTempSubdirectory("rmb-fixture-files-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string PidFile => Path.Combine(_files, "pid.txt");

    private string CountFile => Path.Combine(_files, "count.txt");

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task T_R12_18_tools_resources_prompts_and_progress_of_a_stdio_server_pass_through()
    {
        var (_, client) = await StartAsync(StdioFixture());

        var tools = await client.ListToolsAsync(cancellationToken: Ct);
        var env = await client.CallToolAsync("annapc_fixture_env_check", new Dictionary<string, object?> { ["name"] = "RMB_PLANTED_KEY" }, cancellationToken: Ct);
        var exposed = "rmb://annapc/fixture/" + Uri.EscapeDataString("fixture://notes/readme");
        var resources = await client.ListResourcesAsync(cancellationToken: Ct);
        var readme = await client.ReadResourceAsync(exposed, cancellationToken: Ct);
        var greeting = await client.GetPromptAsync("annapc_fixture_greet", new Dictionary<string, object?> { ["name"] = "Per" }, cancellationToken: Ct);
        var progressCount = 0;
        var slow = await client.CallToolAsync(
            "annapc_fixture_slow", new Dictionary<string, object?> { ["steps"] = 4 },
            new SynchronousProgress(_ => Interlocked.Increment(ref progressCount)), cancellationToken: Ct);

        Assert.StartsWith("[annapc · fixture] ", Assert.Single(tools, tool => tool.Name == "annapc_fixture_echo").Description);
        Assert.Equal("set", ToolResults.Text(env));
        Assert.Contains(resources, resource => resource.Uri == exposed);
        Assert.Equal("fixture readme", Assert.IsType<TextResourceContents>(Assert.Single(readme.Contents)).Text);
        Assert.Equal("Hello, Per", Assert.IsType<TextContentBlock>(Assert.Single(greeting.Messages).Content).Text);
        Assert.Equal("slow done 4", ToolResults.Text(slow));
        await WaitUntilAsync(() => Volatile.Read(ref progressCount) >= 3, TimeSpan.FromSeconds(5), "progress through the chain");
    }

    [Fact]
    public async Task T_R12_19_sampling_and_elicitation_reach_the_ai_app_through_the_chain()
    {
        var options = new McpClientOptions();
#pragma warning disable MCP9005 // Sampling is deprecated from protocol 2026-07-28 but still forwarded for older clients (R12).
        options.Handlers.SamplingHandler = (_, _, _) => ValueTask.FromResult(new CreateMessageResult
        {
            Model = "test-model",
            Role = Role.Assistant,
            Content = [new TextContentBlock { Text = "from the ai app" }],
        });
#pragma warning restore MCP9005
        options.Handlers.ElicitationHandler = (_, _) => ValueTask.FromResult(new ElicitResult
        {
            Action = "accept",
            Content = new Dictionary<string, JsonElement> { ["answer"] = JsonSerializer.SerializeToElement("yes") },
        });
        var (_, client) = await StartAsync(StdioFixture(), options);

        var sampled = await client.CallToolAsync("annapc_fixture_sample", new Dictionary<string, object?> { ["prompt"] = "hi" }, cancellationToken: Ct);
        var elicited = await client.CallToolAsync("annapc_fixture_elicit", new Dictionary<string, object?> { ["question"] = "ok?" }, cancellationToken: Ct);

        Assert.Equal("sampled: from the ai app", ToolResults.Text(sampled));
        Assert.Equal("answer: yes", ToolResults.Text(elicited));
    }

    [Fact]
    public async Task T_R12_20_a_list_change_on_the_target_reaches_the_ai_app()
    {
        var changed = new SemaphoreSlim(0);
        var (_, client) = await StartAsync(StdioFixture(), ListChangedOptions(changed));

        await client.CallToolAsync("annapc_fixture_add_tool", cancellationToken: Ct);

        Assert.True(await changed.WaitAsync(TimeSpan.FromSeconds(15), Ct), "No tools/list_changed reached the AI app");
        await WaitUntilAsync(
            () => client.ListToolsAsync(cancellationToken: Ct).AsTask().GetAwaiter().GetResult().Any(tool => tool.Name == "annapc_fixture_extra"),
            TimeSpan.FromSeconds(10), "the new tool");
    }

    [Fact]
    public async Task T_R6_10_a_local_http_server_on_the_target_passes_through()
    {
        var port = FreePort();
        var fixture = Process.Start(new ProcessStartInfo(RepositoryPaths.FeatureServer, ["--http", port.ToString()])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        _started.Add(fixture);
        await WaitForPortAsync(port);

        var (_, client) = await StartAsync(new Dictionary<string, object?>
        {
            ["name"] = "web",
            ["type"] = "http",
            ["url"] = $"http://127.0.0.1:{port}/mcp",
            ["headers"] = new Dictionary<string, string> { ["Authorization"] = "Bearer " + PlantedKey },
        });
        var echo = await client.CallToolAsync("annapc_web_echo", new Dictionary<string, object?> { ["text"] = "over http" }, cancellationToken: Ct);

        Assert.Equal("echo: over http", ToolResults.Text(echo));
    }

    [Fact]
    public async Task T_S13_04_a_killed_host_leaves_no_server_process_behind()
    {
        var (chain, client) = await StartAsync(StdioFixture());
        await client.CallToolAsync("annapc_fixture_echo", new Dictionary<string, object?> { ["text"] = "start" }, cancellationToken: Ct);
        var pid = await ReadPidAsync();

        await chain.StopHostAsync();

        await AssertExitedAsync(pid, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task T_S13_05_disconnect_stops_the_server_processes()
    {
        var (chain, client) = await StartAsync(StdioFixture());
        await client.CallToolAsync("annapc_fixture_echo", new Dictionary<string, object?> { ["text"] = "start" }, cancellationToken: Ct);
        var pid = await ReadPidAsync();

        await chain.Host!.WriteLineAsync("disconnect");
        await chain.Host.WaitForLineAsync("^SHARING PAUSED$", Wait);

        await AssertExitedAsync(pid, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task T_S13_06_a_server_over_its_memory_limit_is_stopped_and_the_stop_is_logged()
    {
        var fixture = StdioFixture();
        fixture["memoryLimitMb"] = 150;
        var (chain, client) = await StartAsync(fixture);
        await client.CallToolAsync("annapc_fixture_echo", new Dictionary<string, object?> { ["text"] = "start" }, cancellationToken: Ct);
        var pid = await ReadPidAsync();

        var call = client.CallToolAsync("annapc_fixture_allocate", new Dictionary<string, object?> { ["megabytes"] = 600 }, cancellationToken: Ct).AsTask();
        await chain.Host!.WaitForLineAsync("^SERVER STOPPED fixture memory$", TimeSpan.FromSeconds(30));

        await AssertExitedAsync(pid, TimeSpan.FromSeconds(5));
        await Record.ExceptionAsync(() => call.WaitAsync(TimeSpan.FromSeconds(10), Ct));
    }

    [Fact]
    public async Task T_S16_03_configuration_secrets_stay_on_the_host()
    {
        var broken = new Dictionary<string, object?>
        {
            ["name"] = "broken",
            ["type"] = "stdio",
            ["command"] = Path.Combine(_files, "missing.exe"),
            ["args"] = new[] { PlantedArgument },
            ["env"] = new Dictionary<string, string> { ["API_KEY"] = PlantedKey },
        };
        var (chain, client) = await StartAsync(new[] { StdioFixture(), broken });

        var tools = await client.ListToolsAsync(cancellationToken: Ct);
        await client.CallToolAsync("annapc_fixture_echo", new Dictionary<string, object?> { ["text"] = PlantedKey }, cancellationToken: Ct);
        var exportPath = Path.Combine(chain.Workspace, "activity.csv");
        await chain.Host!.WriteLineAsync($"export {exportPath}");
        await chain.Host.WaitForLineAsync($@"^EXPORTED \d+ {Regex.Escape(exportPath)}$", Wait);

        var hostOutput = string.Join("\n", chain.Host.DrainOutput());
        Assert.Matches(@"(?m)^SERVER UNAVAILABLE broken ", hostOutput);
        AssertNoSecrets(hostOutput, "Host output");
        AssertNoSecrets(JsonSerializer.Serialize(tools.Select(tool => tool.ProtocolTool)), "tool list");
        AssertNoSecrets(await File.ReadAllTextAsync(exportPath, Ct), "activity log export");
        foreach (var file in Directory.EnumerateFiles(chain.BridgeData, "*", SearchOption.AllDirectories))
        {
            AssertNoSecrets(ReadShared(file), file);
        }
    }

    [Fact]
    public async Task T_R15_02_one_bridge_serves_two_targets()
    {
        var anna = NewChain(StdioFixture(), alias: "annapc");
        await anna.StartHostAsync();
        await anna.PairAsync();
        var per = NewChain(StdioFixture("per"), alias: "perpc", sharedBridgeData: anna.BridgeData);
        await per.StartHostAsync();
        await per.PairAsync();
        var client = await anna.ConnectThroughShimAsync();
        await anna.ReadHelloUntilItWorksAsync(client, Wait);

        string annaEcho;
        string perEcho;
        try
        {
            annaEcho = await CallUntilItWorksAsync(client, "annapc_fixture_echo", "a");
            perEcho = await CallUntilItWorksAsync(client, "perpc_fixture_echo", "p");
        }
        catch (Exception exception) when (exception is McpException or Xunit.Sdk.XunitException)
        {
            var tools = string.Join(", ", (await client.ListToolsAsync(cancellationToken: Ct)).Select(tool => tool.Name));
            Assert.Fail($"{exception.Message}\nTools: {tools}\nHost annapc:\n{string.Join("\n", anna.Host!.DrainOutput())}\nHost perpc:\n{string.Join("\n", per.Host!.DrainOutput())}");
            throw;
        }

        Assert.Equal("echo: a", annaEcho);
        Assert.Equal("echo: p", perEcho);
    }

    [Fact]
    public async Task T_R13_04_the_ai_app_is_told_the_tools_changed_when_a_target_comes_back()
    {
        var changed = new SemaphoreSlim(0);
        var (chain, client) = await StartAsync(StdioFixture(), ListChangedOptions(changed));
        while (await changed.WaitAsync(TimeSpan.FromMilliseconds(500), Ct))
        {
            // Drain the notifications from the first connection.
        }

        await chain.StopHostAsync();
        await chain.StartHostAsync();

        Assert.True(await changed.WaitAsync(TimeSpan.FromSeconds(60), Ct), "No list change after the target came back");
    }

    [Fact]
    public async Task T_N6_03_a_call_cut_off_by_the_target_going_away_fails_clearly_and_is_not_repeated()
    {
        var (chain, client) = await StartAsync(StdioFixture());
        var call = client.CallToolAsync("annapc_fixture_slow", new Dictionary<string, object?> { ["steps"] = 100 }, cancellationToken: Ct).AsTask();
        await WaitUntilAsync(() => File.Exists(CountFile), TimeSpan.FromSeconds(10), "the slow call to start");

        await chain.StopHostAsync();
        var stopwatch = Stopwatch.StartNew();
        string message;
        try
        {
            var result = await call.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Assert.True(result.IsError);
            message = ToolResults.Text(result);
        }
        catch (McpException exception)
        {
            message = exception.Message;
        }

        Assert.True(stopwatch.Elapsed <= TimeSpan.FromSeconds(5), $"Took {stopwatch.Elapsed}");
        Assert.Contains("annapc", message);
        await chain.StartHostAsync();
        await chain.ReadHelloUntilItWorksAsync(client, TimeSpan.FromSeconds(60));
        await Task.Delay(TimeSpan.FromSeconds(3), Ct);
        Assert.Single(await File.ReadAllLinesAsync(CountFile, Ct), line => line.Length > 0);
    }

    public async ValueTask DisposeAsync()
    {
        for (var index = _chains.Count - 1; index >= 0; index--)
        {
            await _chains[index].DisposeAsync();
        }

        foreach (var process in _started)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }

            process.Dispose();
        }

        try
        {
            Directory.Delete(_files, recursive: true);
        }
        catch (IOException)
        {
            // A process may hold a file for a moment.
        }
    }

    // Each fixture instance gets its own PID and count files; two instances writing one file at once would crash one of them.
    private Dictionary<string, object?> StdioFixture(string tag = "") => new()
    {
        ["name"] = "fixture",
        ["type"] = "stdio",
        ["command"] = RepositoryPaths.FeatureServer,
        ["args"] = new[] { PlantedArgument },
        ["env"] = new Dictionary<string, string>
        {
            ["RMB_FIXTURE_PID_FILE"] = tag.Length == 0 ? PidFile : Path.Combine(_files, $"pid-{tag}.txt"),
            ["RMB_FIXTURE_COUNT_FILE"] = tag.Length == 0 ? CountFile : Path.Combine(_files, $"count-{tag}.txt"),
            ["RMB_PLANTED_KEY"] = PlantedKey,
        },
    };

    private TestChain NewChain(object servers, string alias = "annapc", string? sharedBridgeData = null)
    {
        var list = servers is Dictionary<string, object?> single ? new[] { single } : (Dictionary<string, object?>[])servers;
        var chain = new TestChain(relay.RelayUrl, alias, extraHostSettings: new Dictionary<string, object?> { ["servers"] = list }, sharedBridgeData: sharedBridgeData);
        _chains.Add(chain);
        return chain;
    }

    private async Task<(TestChain Chain, McpClient Client)> StartAsync(object servers, McpClientOptions? options = null)
    {
        var chain = NewChain(servers);
        await chain.StartHostAsync();
        await chain.PairAsync();
        var client = await chain.ConnectThroughShimAsync(options);
        await chain.ReadHelloUntilItWorksAsync(client, Wait);
        return (chain, client);
    }

    private static async Task<string> CallUntilItWorksAsync(McpClient client, string tool, string text)
    {
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                var result = await client.CallToolAsync(tool, new Dictionary<string, object?> { ["text"] = text }, cancellationToken: Ct);
                if (result.IsError != true)
                {
                    return ToolResults.Text(result);
                }
            }
            catch (McpException) when (stopwatch.Elapsed < Wait)
            {
            }

            Assert.True(stopwatch.Elapsed < Wait, $"{tool} never worked");
            await Task.Delay(500, Ct);
        }
    }

    private static McpClientOptions ListChangedOptions(SemaphoreSlim signal)
    {
        var options = new McpClientOptions();
        options.Handlers.NotificationHandlers = [new(NotificationMethods.ToolListChangedNotification, (_, _) =>
        {
            signal.Release();
            return ValueTask.CompletedTask;
        })];
        return options;
    }

    private async Task<int> ReadPidAsync()
    {
        await WaitUntilAsync(() => File.Exists(PidFile), TimeSpan.FromSeconds(10), "the fixture's PID file");
        return int.Parse(await File.ReadAllTextAsync(PidFile, Ct));
    }

    private static void AssertNoSecrets(string text, string where)
    {
        Assert.False(text.Contains(PlantedKey, StringComparison.Ordinal), $"{where} holds the planted key");
        Assert.False(text.Contains("PlantedArgumentValue77", StringComparison.Ordinal), $"{where} holds the planted argument");
    }

    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static async Task AssertExitedAsync(int pid, TimeSpan limit)
    {
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                if (process.HasExited)
                {
                    return;
                }
            }
            catch (ArgumentException)
            {
                return;
            }

            Assert.True(stopwatch.Elapsed < limit, $"Server process {pid} still running after {limit}");
            await Task.Delay(100, Ct);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan limit, string what)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(stopwatch.Elapsed < limit, "Timed out waiting for " + what);
            await Task.Delay(100, Ct);
        }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task WaitForPortAsync(int port)
    {
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, port, Ct);
                return;
            }
            catch (SocketException) when (stopwatch.Elapsed < TimeSpan.FromSeconds(20))
            {
                await Task.Delay(200, Ct);
            }
        }
    }

    private sealed class SynchronousProgress(Action<ProgressNotificationValue> report) : IProgress<ProgressNotificationValue>
    {
        public void Report(ProgressNotificationValue value) => report(value);
    }
}
