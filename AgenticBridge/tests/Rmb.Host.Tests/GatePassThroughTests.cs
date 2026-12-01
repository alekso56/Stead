using System.Diagnostics;
using Microsoft.Extensions.Time.Testing;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Rmb.FeatureServer;
using Rmb.Host.Control;
using Rmb.TestSupport;

namespace Rmb.Host.Tests;

/// <summary>R12 at the Host: everything besides tool calls passes through the approval gate. Contract M2c-C1 §2.1.</summary>
public sealed class GatePassThroughTests : IAsyncLifetime
{
    private static readonly Caller Anna = new("0123456789abcdef0123456789abcdef", "Anna's laptop");

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));
    private readonly string _workspace = Directory.CreateTempSubdirectory("rmb-gate-pass-").FullName;
    private readonly List<InMemoryMcp> _connections = [];
    private ActivityLog _log = null!;
    private ApprovalGate _gate = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _log = new ActivityLog(Path.Combine(_workspace, "activity.db"), _clock, TimeSpan.FromDays(90));
        _gate = new ApprovalGate(new NeverAsked(), _log, _clock, TimeSpan.FromMinutes(2));
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task T_R12_05_resources_and_templates_pass_through_and_reads_are_logged()
    {
        var client = await GuardedAsync(ServerPolicy.AllowReadOnly);

        var resources = await client.ListResourcesAsync(cancellationToken: Ct);
        var templates = await client.ListResourceTemplatesAsync(cancellationToken: Ct);
        var readme = await client.ReadResourceAsync("fixture://notes/readme", cancellationToken: Ct);
        var note = await client.ReadResourceAsync("fixture://notes/todo", cancellationToken: Ct);

        Assert.Contains(resources, resource => resource.Uri == "fixture://notes/readme");
        Assert.Contains(templates, template => template.UriTemplate == "fixture://notes/{name}");
        Assert.Equal("fixture readme", Assert.IsType<TextResourceContents>(Assert.Single(readme.Contents)).Text);
        Assert.Equal("note todo", Assert.IsType<TextResourceContents>(Assert.Single(note.Contents)).Text);
        Assert.Contains(_log.ReadAll(), entry => entry.Tool == "resources/read" && entry.Arguments.Contains("fixture://notes/readme"));
    }

    [Fact]
    public async Task T_R12_05_deny_all_denies_resource_reads()
    {
        var client = await GuardedAsync(ServerPolicy.DenyAll);

        var exception = await Assert.ThrowsAnyAsync<McpException>(() => client.ReadResourceAsync("fixture://notes/readme", cancellationToken: Ct).AsTask());

        Assert.Contains("denied", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task T_R12_06_prompts_pass_through()
    {
        var client = await GuardedAsync(ServerPolicy.AllowReadOnly);

        var prompts = await client.ListPromptsAsync(cancellationToken: Ct);
        var greeting = await client.GetPromptAsync("greet", new Dictionary<string, object?> { ["name"] = "Per" }, cancellationToken: Ct);

        Assert.Contains(prompts, prompt => prompt.Name == "greet");
        var message = Assert.Single(greeting.Messages);
        Assert.Equal("Hello, Per", Assert.IsType<TextContentBlock>(message.Content).Text);
    }

    [Fact]
    public async Task T_R12_07_tool_list_changes_are_forwarded()
    {
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = new McpClientOptions();
        options.Handlers.NotificationHandlers = [new(NotificationMethods.ToolListChangedNotification, (_, _) =>
        {
            changed.TrySetResult();
            return ValueTask.CompletedTask;
        })];
        var client = await GuardedAsync(ServerPolicy.AllowReadOnly, options);

        await client.CallToolAsync("add_tool", cancellationToken: Ct);
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var tools = await client.ListToolsAsync(cancellationToken: Ct);

        Assert.Contains(tools, tool => tool.Name == "extra");
    }

    [Fact]
    public async Task T_R12_08_progress_notifications_reach_the_caller()
    {
        var client = await GuardedAsync(ServerPolicy.AllowReadOnly);
        var reports = new List<ProgressNotificationValue>();
        var progress = new SynchronousProgress(value => { lock (reports) { reports.Add(value); } });

        var result = await client.CallToolAsync("slow", new Dictionary<string, object?> { ["steps"] = 4 }, progress, cancellationToken: Ct);

        Assert.Equal("slow done 4", ToolResults.Text(result));
        await WaitUntilAsync(() => { lock (reports) { return reports.Count >= 3; } }, "progress reports");
    }

    [Fact]
    public async Task T_R12_09_sampling_is_forwarded_to_a_client_that_supports_it()
    {
        var options = new McpClientOptions();
#pragma warning disable MCP9005 // Sampling is deprecated from protocol 2026-07-28 but still forwarded for older clients (R12).
        options.Handlers.SamplingHandler = (request, _, _) => ValueTask.FromResult(new CreateMessageResult
        {
            Model = "test-model",
            Role = Role.Assistant,
            Content = [new TextContentBlock { Text = "sampled reply" }],
        });
#pragma warning restore MCP9005
        var client = await GuardedAsync(ServerPolicy.AllowReadOnly, options);

        var result = await client.CallToolAsync("sample", new Dictionary<string, object?> { ["prompt"] = "say hi" }, cancellationToken: Ct);

        Assert.True(result.IsError != true, ToolResults.Text(result));
        Assert.Equal("sampled: sampled reply", ToolResults.Text(result));
    }

    [Fact]
    public async Task T_R12_09_sampling_is_refused_for_a_client_without_the_capability()
    {
        var client = await GuardedAsync(ServerPolicy.AllowReadOnly);

        var result = await client.CallToolAsync("sample", new Dictionary<string, object?> { ["prompt"] = "say hi" }, cancellationToken: Ct);

        Assert.True(result.IsError);
        Assert.Contains("not supported", ToolResults.Text(result), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task T_R12_10_elicitation_is_forwarded_to_a_client_that_supports_it()
    {
        var options = new McpClientOptions();
        options.Handlers.ElicitationHandler = (request, _) => ValueTask.FromResult(new ElicitResult
        {
            Action = "accept",
            Content = new Dictionary<string, System.Text.Json.JsonElement> { ["answer"] = System.Text.Json.JsonSerializer.SerializeToElement("blue") },
        });
        var client = await GuardedAsync(ServerPolicy.AllowReadOnly, options);

        var result = await client.CallToolAsync("elicit", new Dictionary<string, object?> { ["question"] = "Favourite colour?" }, cancellationToken: Ct);

        Assert.Equal("answer: blue", ToolResults.Text(result));
    }

    [Fact]
    public async Task T_R12_11_cancelling_a_call_cancels_it_on_the_server()
    {
        var client = await GuardedAsync(ServerPolicy.AllowReadOnly);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var stopwatch = Stopwatch.StartNew();

        var call = client.CallToolAsync("slow", new Dictionary<string, object?> { ["steps"] = 100 }, cancellationToken: cancel.Token).AsTask();
        await Task.Delay(500, Ct);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"Took {stopwatch.Elapsed}");
    }

    public async ValueTask DisposeAsync()
    {
        for (var index = _connections.Count - 1; index >= 0; index--)
        {
            await _connections[index].DisposeAsync();
        }

        _log.Dispose();
        try
        {
            Directory.Delete(_workspace, recursive: true);
        }
        catch (IOException)
        {
            // SQLite may still hold the file briefly.
        }
    }

    private async Task<McpClient> GuardedAsync(ServerPolicy policy, McpClientOptions? clientOptions = null)
    {
        var link = _gate.CreateLink();
        var inner = await InMemoryMcp.StartAsync(FeatureServerHost.CreateOptions(), Ct, link.InnerClientOptions);
        _connections.Add(inner);
        var guarded = await InMemoryMcp.StartAsync(_gate.CreateGuardedServerOptions("fixture", inner.Client, policy, Anna, link), Ct, clientOptions);
        _connections.Add(guarded);
        return guarded.Client;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), "Timed out waiting for " + what);
            await Task.Delay(50, Ct);
        }
    }

    private sealed class NeverAsked : IOwnerPrompt
    {
        public Task<ApprovalDecision> AskAsync(ApprovalRequest request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Read-only fixture tools must not need approval: " + request.Tool);
    }

    private sealed class SynchronousProgress(Action<ProgressNotificationValue> report) : IProgress<ProgressNotificationValue>
    {
        public void Report(ProgressNotificationValue value) => report(value);
    }
}
