using System.Diagnostics;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Rmb.Bridge.Naming;
using Rmb.Bridge.Routing;
using Rmb.FeatureServer;
using Rmb.TestSupport;

namespace Rmb.Bridge.Tests;

/// <summary>R12, R13, R15, N6 at the Bridge: aggregation of everything besides tools, several targets, offline. Contract M2c-C1 §2.2–§2.4.</summary>
public sealed class PassThroughTests : IAsyncLifetime
{
    private readonly string _directory = Directory.CreateTempSubdirectory("rmb-bridge-pass-").FullName;
    private readonly List<InMemoryMcp> _connections = [];
    private readonly CancellationTokenSource _annaDisconnected = new();
    private BridgeServer _bridge = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _bridge = new BridgeServer(new ToolNameRegistry(new JsonFileAliasStore(Path.Combine(_directory, "aliases.json"))));
        await AddTargetAsync("annapc", _annaDisconnected.Token);
    }

    [Fact]
    public async Task T_R12_12_tools_and_prompts_get_exposed_names_and_descriptions_name_the_target()
    {
        var client = await FrontAsync();

        var tools = await client.ListToolsAsync(cancellationToken: Ct);
        var prompts = await client.ListPromptsAsync(cancellationToken: Ct);
        var greeting = await client.GetPromptAsync("annapc_fixture_greet", new Dictionary<string, object?> { ["name"] = "Per" }, cancellationToken: Ct);

        var echo = Assert.Single(tools, tool => tool.Name == "annapc_fixture_echo");
        Assert.StartsWith("[annapc · fixture] ", echo.Description);
        Assert.EndsWith("Echoes text.", echo.Description);
        var greet = Assert.Single(prompts, prompt => prompt.Name == "annapc_fixture_greet");
        Assert.StartsWith("[annapc · fixture] ", greet.Description);
        Assert.Equal("Hello, Per", Assert.IsType<TextContentBlock>(Assert.Single(greeting.Messages).Content).Text);
    }

    [Fact]
    public async Task T_R12_13_resource_uris_are_rewritten_and_read_back_from_the_right_server()
    {
        var client = await FrontAsync();
        var exposed = "rmb://annapc/fixture/" + Uri.EscapeDataString("fixture://notes/readme");

        var resources = await client.ListResourcesAsync(cancellationToken: Ct);
        var templates = await client.ListResourceTemplatesAsync(cancellationToken: Ct);
        var readme = await client.ReadResourceAsync(exposed, cancellationToken: Ct);
        var note = await client.ReadResourceAsync("rmb://annapc/fixture/" + Uri.EscapeDataString("fixture://notes/todo"), cancellationToken: Ct);

        var resource = Assert.Single(resources, item => item.Uri == exposed);
        Assert.StartsWith("[annapc · fixture] ", resource.Description);
        Assert.Contains(templates, template => template.UriTemplate == "rmb://annapc/fixture/fixture://notes/{name}");
        var contents = Assert.IsType<TextResourceContents>(Assert.Single(readme.Contents));
        Assert.Equal("fixture readme", contents.Text);
        Assert.Equal(exposed, contents.Uri);
        Assert.Equal("note todo", Assert.IsType<TextResourceContents>(Assert.Single(note.Contents)).Text);
    }

    [Fact]
    public async Task T_R12_13_unknown_or_malformed_resource_uris_are_errors()
    {
        var client = await FrontAsync();

        await Assert.ThrowsAnyAsync<McpException>(() => client.ReadResourceAsync("rmb://nosuch/fixture/x", cancellationToken: Ct).AsTask());
        await Assert.ThrowsAnyAsync<McpException>(() => client.ReadResourceAsync("rmb://annapc", cancellationToken: Ct).AsTask());
        await Assert.ThrowsAnyAsync<McpException>(() => client.ReadResourceAsync("fixture://notes/readme", cancellationToken: Ct).AsTask());
    }

    [Fact]
    public async Task T_R12_14_list_changes_from_a_target_and_new_targets_reach_every_client()
    {
        var firstChanged = new SemaphoreSlim(0);
        var secondChanged = new SemaphoreSlim(0);
        var first = await FrontAsync(ListChangedOptions(firstChanged));
        var second = await FrontAsync(ListChangedOptions(secondChanged));

        await first.CallToolAsync("annapc_fixture_add_tool", cancellationToken: Ct);
        Assert.True(await firstChanged.WaitAsync(TimeSpan.FromSeconds(10), Ct), "No list change at the first client");
        Assert.True(await secondChanged.WaitAsync(TimeSpan.FromSeconds(10), Ct), "No list change at the second client");
        Assert.Contains(await first.ListToolsAsync(cancellationToken: Ct), tool => tool.Name == "annapc_fixture_extra");

        await AddTargetAsync("perpc", CancellationToken.None);
        Assert.True(await secondChanged.WaitAsync(TimeSpan.FromSeconds(10), Ct), "No list change when a target was added");
    }

    [Fact]
    public async Task T_R12_15_progress_reaches_the_calling_client()
    {
        var client = await FrontAsync();
        var count = 0;
        var progress = new SynchronousProgress(_ => Interlocked.Increment(ref count));

        var result = await client.CallToolAsync("annapc_fixture_slow", new Dictionary<string, object?> { ["steps"] = 4 }, progress, cancellationToken: Ct);

        Assert.Equal("slow done 4", ToolResults.Text(result));
        await WaitUntilAsync(() => Volatile.Read(ref count) >= 3, TimeSpan.FromSeconds(5), "progress reports");
    }

    [Fact]
    public async Task T_R12_16_sampling_goes_to_the_client_whose_call_triggered_it()
    {
        var withSampling = await FrontAsync(SamplingOptions("reply for the caller"));
        var other = await FrontAsync(SamplingOptions("reply for someone else"));

        var result = await withSampling.CallToolAsync("annapc_fixture_sample", new Dictionary<string, object?> { ["prompt"] = "hi" }, cancellationToken: Ct);

        Assert.Equal("sampled: reply for the caller", ToolResults.Text(result));
        Assert.NotNull(other);
    }

    [Fact]
    public async Task T_R12_16_sampling_and_elicitation_are_refused_for_a_client_without_the_capability()
    {
        var client = await FrontAsync();

        var sampled = await client.CallToolAsync("annapc_fixture_sample", new Dictionary<string, object?> { ["prompt"] = "hi" }, cancellationToken: Ct);
        var elicited = await client.CallToolAsync("annapc_fixture_elicit", new Dictionary<string, object?> { ["question"] = "?" }, cancellationToken: Ct);

        Assert.True(sampled.IsError);
        Assert.Contains("not supported", ToolResults.Text(sampled), StringComparison.OrdinalIgnoreCase);
        Assert.True(elicited.IsError);
        Assert.Contains("not supported", ToolResults.Text(elicited), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task T_R12_17_elicitation_goes_to_the_calling_client()
    {
        var options = new McpClientOptions();
        options.Handlers.ElicitationHandler = (_, _) => ValueTask.FromResult(new ElicitResult
        {
            Action = "accept",
            Content = new Dictionary<string, System.Text.Json.JsonElement> { ["answer"] = System.Text.Json.JsonSerializer.SerializeToElement("green") },
        });
        var client = await FrontAsync(options);

        var result = await client.CallToolAsync("annapc_fixture_elicit", new Dictionary<string, object?> { ["question"] = "Colour?" }, cancellationToken: Ct);

        Assert.Equal("answer: green", ToolResults.Text(result));
    }

    [Fact]
    public async Task T_R15_01_two_targets_are_served_side_by_side()
    {
        await AddTargetAsync("perpc", CancellationToken.None);
        var client = await FrontAsync();

        var names = (await client.ListToolsAsync(cancellationToken: Ct)).Select(tool => tool.Name).ToArray();
        var anna = await client.CallToolAsync("annapc_fixture_echo", new Dictionary<string, object?> { ["text"] = "a" }, cancellationToken: Ct);
        var per = await client.CallToolAsync("perpc_fixture_echo", new Dictionary<string, object?> { ["text"] = "p" }, cancellationToken: Ct);

        Assert.Contains("annapc_fixture_echo", names);
        Assert.Contains("perpc_fixture_echo", names);
        Assert.Equal("echo: a", ToolResults.Text(anna));
        Assert.Equal("echo: p", ToolResults.Text(per));
    }

    [Fact]
    public async Task T_N6_02_a_call_in_flight_fails_within_5_seconds_when_its_target_drops_and_is_not_repeated()
    {
        await AddTargetAsync("perpc", CancellationToken.None);
        var client = await FrontAsync();
        var call = client.CallToolAsync("annapc_fixture_slow", new Dictionary<string, object?> { ["steps"] = 100 }, cancellationToken: Ct).AsTask();
        await Task.Delay(500, Ct);

        var stopwatch = Stopwatch.StartNew();
        await _annaDisconnected.CancelAsync();
        string message;
        try
        {
            var result = await call.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Assert.True(result.IsError, "A call cut off by a dropped target must fail");
            message = ToolResults.Text(result);
        }
        catch (McpException exception)
        {
            message = exception.Message;
        }

        Assert.True(stopwatch.Elapsed <= TimeSpan.FromSeconds(5), $"Took {stopwatch.Elapsed}");
        Assert.Contains("annapc", message);
        Assert.True(
            message.Contains("offline", StringComparison.OrdinalIgnoreCase) || message.Contains("connection lost", StringComparison.OrdinalIgnoreCase),
            message);
        var per = await client.CallToolAsync("perpc_fixture_echo", new Dictionary<string, object?> { ["text"] = "still here" }, cancellationToken: Ct);
        Assert.Equal("echo: still here", ToolResults.Text(per));
    }

    [Fact]
    public async Task T_R13_03_resource_reads_and_prompts_of_an_offline_target_name_it()
    {
        var client = await FrontAsync();
        await _annaDisconnected.CancelAsync();

        var read = await Assert.ThrowsAnyAsync<McpException>(() => client.ReadResourceAsync(
            "rmb://annapc/fixture/" + Uri.EscapeDataString("fixture://notes/readme"), cancellationToken: Ct).AsTask());
        var prompt = await Assert.ThrowsAnyAsync<McpException>(() => client.GetPromptAsync(
            "annapc_fixture_greet", new Dictionary<string, object?> { ["name"] = "x" }, cancellationToken: Ct).AsTask());

        Assert.Contains("annapc", read.Message);
        Assert.Contains("offline", read.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("annapc", prompt.Message);
        Assert.Contains("offline", prompt.Message, StringComparison.OrdinalIgnoreCase);
    }

    public async ValueTask DisposeAsync()
    {
        for (var index = _connections.Count - 1; index >= 0; index--)
        {
            await _connections[index].DisposeAsync();
        }

        await _bridge.DisposeAsync();
        _annaDisconnected.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private async Task AddTargetAsync(string alias, CancellationToken disconnected)
    {
        var remote = await InMemoryMcp.StartAsync(FeatureServerHost.CreateOptions(), Ct, _bridge.CreateRemoteClientOptions(alias, "fixture"));
        _connections.Add(remote);
        _bridge.TrackTarget(alias);
        _bridge.AddRemoteServer(alias, "fixture", remote.Client, disconnected);
    }

    private async Task<McpClient> FrontAsync(McpClientOptions? options = null)
    {
        var front = await InMemoryMcp.StartAsync(_bridge.CreateServerOptions(), Ct, options);
        _connections.Add(front);
        return front.Client;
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

    private static McpClientOptions SamplingOptions(string reply)
    {
        var options = new McpClientOptions();
#pragma warning disable MCP9005 // Sampling is deprecated from protocol 2026-07-28 but still forwarded for older clients (R12).
        options.Handlers.SamplingHandler = (_, _, _) => ValueTask.FromResult(new CreateMessageResult
        {
            Model = "test-model",
            Role = Role.Assistant,
            Content = [new TextContentBlock { Text = reply }],
        });
#pragma warning restore MCP9005
        return options;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan limit, string what)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(stopwatch.Elapsed < limit, "Timed out waiting for " + what);
            await Task.Delay(50, Ct);
        }
    }

    private sealed class SynchronousProgress(Action<ProgressNotificationValue> report) : IProgress<ProgressNotificationValue>
    {
        public void Report(ProgressNotificationValue value) => report(value);
    }
}
