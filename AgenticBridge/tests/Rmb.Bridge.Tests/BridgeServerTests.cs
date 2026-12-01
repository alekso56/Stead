using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Rmb.Bridge.Naming;
using Rmb.Bridge.Routing;
using Rmb.TestSupport;

namespace Rmb.Bridge.Tests;

/// <summary>R12 (M1 part): aggregation and routing of tool calls. Contract M1-C1.</summary>
public sealed class BridgeServerTests : IAsyncLifetime
{
    private readonly string _directory = Directory.CreateTempSubdirectory("rmb-bridge-").FullName;
    private readonly TaskCompletionSource _waitStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _waitCancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private InMemoryMcp _filesBackend = null!;
    private InMemoryMcp _notesBackend = null!;
    private BridgeServer _bridge = null!;
    private InMemoryMcp _front = null!;

    private static CancellationToken Timeout => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _filesBackend = await InMemoryMcp.StartAsync(
            InMemoryMcp.ServerWithTools(
                McpServerTool.Create((string path) => $"content of {path}", new() { Name = "read_file" }),
                McpServerTool.Create(
                    () => new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = "boom" }] },
                    new() { Name = "fail" }),
                McpServerTool.Create(WaitUntilCancelledAsync, new() { Name = "wait" })),
            Timeout);
        _notesBackend = await InMemoryMcp.StartAsync(
            InMemoryMcp.ServerWithTools(
                McpServerTool.Create(() => "note one", new() { Name = "list_notes" })),
            Timeout);

        _bridge = new BridgeServer(new ToolNameRegistry(new JsonFileAliasStore(Path.Combine(_directory, "aliases.json"))));
        _bridge.AddRemoteServer("annapc", "files", _filesBackend.Client);
        _bridge.AddRemoteServer("annapc", "notes", _notesBackend.Client);

        _front = await InMemoryMcp.StartAsync(_bridge.CreateServerOptions(), Timeout);
    }

    [Fact]
    public async Task T_R12_01_tool_list_contains_every_shared_servers_tools_under_exposed_names()
    {
        var tools = await _front.Client.ListToolsAsync(cancellationToken: Timeout);

        var names = tools.Select(tool => tool.ProtocolTool.Name).ToHashSet();
        Assert.Contains("annapc_files_read_file", names);
        Assert.Contains("annapc_files_fail", names);
        Assert.Contains("annapc_files_wait", names);
        Assert.Contains("annapc_notes_list_notes", names);
    }

    [Fact]
    public async Task T_R12_02_tool_calls_are_routed_and_results_returned_unchanged()
    {
        var read = await _front.Client.CallToolAsync(
            "annapc_files_read_file",
            new Dictionary<string, object?> { ["path"] = @"C:\shared\hello.txt" },
            cancellationToken: Timeout);
        var notes = await _front.Client.CallToolAsync("annapc_notes_list_notes", cancellationToken: Timeout);

        Assert.NotEqual(true, read.IsError);
        Assert.Equal(@"content of C:\shared\hello.txt", ToolResults.Text(read));
        Assert.Equal("note one", ToolResults.Text(notes));
    }

    [Fact]
    public async Task T_R12_02_tool_errors_are_passed_through_as_tool_errors()
    {
        var result = await _front.Client.CallToolAsync("annapc_files_fail", cancellationToken: Timeout);

        Assert.True(result.IsError);
        Assert.Equal("boom", ToolResults.Text(result));
    }

    [Fact]
    public async Task T_R12_03_unknown_tool_names_give_an_mcp_error_and_the_bridge_keeps_working()
    {
        var refused = false;
        try
        {
            var result = await _front.Client.CallToolAsync("annapc_files_does_not_exist", cancellationToken: Timeout);
            refused = result.IsError == true;
        }
        catch (McpException)
        {
            refused = true;
        }

        Assert.True(refused, "An unknown tool name must be refused");
        var tools = await _front.Client.ListToolsAsync(cancellationToken: Timeout);
        Assert.NotEmpty(tools);
    }

    [Fact]
    public async Task T_R12_04_cancelling_a_call_cancels_it_on_the_shared_server()
    {
        using var callCancellation = CancellationTokenSource.CreateLinkedTokenSource(Timeout);
        var call = _front.Client.CallToolAsync("annapc_files_wait", cancellationToken: callCancellation.Token).AsTask();

        await _waitStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), Timeout);
        await callCancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        await _waitCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5), Timeout);
    }

    public async ValueTask DisposeAsync()
    {
        await _front.DisposeAsync();
        await _bridge.DisposeAsync();
        await _notesBackend.DisposeAsync();
        await _filesBackend.DisposeAsync();
        Directory.Delete(_directory, recursive: true);
    }

    private async Task<string> WaitUntilCancelledAsync(CancellationToken cancellationToken)
    {
        _waitStarted.TrySetResult();
        try
        {
            await Task.Delay(System.Threading.Timeout.Infinite, cancellationToken);
            return "not cancelled";
        }
        catch (OperationCanceledException)
        {
            _waitCancelled.TrySetResult();
            throw;
        }
    }
}
