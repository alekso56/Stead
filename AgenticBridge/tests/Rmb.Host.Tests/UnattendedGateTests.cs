using Microsoft.Extensions.Time.Testing;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Rmb.Host.Control;
using Rmb.Host.Terminal;
using Rmb.TestSupport;

namespace Rmb.Host.Tests;

/// <summary>R23, S20: what runs without asking on a PC nobody sits at. Contract M3n-C1 §2.1.</summary>
public sealed class UnattendedGateTests : IAsyncLifetime
{
    private static readonly Caller Anna = new("0123456789abcdef0123456789abcdef", "Anna's laptop");
    private static readonly Caller Later = new("fedcba9876543210fedcba9876543210", "New laptop");

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));
    private readonly string _workspace = Directory.CreateTempSubdirectory("rmb-unattended-gate-").FullName;
    private readonly Prompt _prompt = new();
    private readonly List<InMemoryMcp> _connections = [];
    private InMemoryMcp _inner = null!;
    private ActivityLog _log = null!;
    private ApprovalRuleStore _rules = null!;
    private UnattendedStore _store = null!;
    private ApprovalGate _gate = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _inner = await InMemoryMcp.StartAsync(InMemoryMcp.ServerWithTools(
            McpServerTool.Create((string command) => $"ran {command}", new() { Name = "run_command", ReadOnly = false }),
            McpServerTool.Create((string name) => $"changed {name}", new() { Name = "change", ReadOnly = false }),
            McpServerTool.Create((string name) => $"added {name}", new() { Name = "add_server", ReadOnly = false })), Ct);
        _log = new ActivityLog(Path.Combine(_workspace, "activity.db"), _clock, TimeSpan.FromDays(90));
        _rules = new ApprovalRuleStore(Path.Combine(_workspace, "approval-rules.json"), _clock);
        _store = new UnattendedStore(Path.Combine(_workspace, "unattended.json"));
        _gate = new ApprovalGate(_prompt, _log, _clock, TimeSpan.FromMinutes(2), new TerminalGrantScopes(), _rules, () => false, _store.Covers);
    }

    [Fact]
    public async Task T_KEEP_10_a_covered_device_runs_commands_and_changes_its_servers_without_asking()
    {
        _store.TurnOn([Anna.DeviceId], []);

        Assert.Equal("ran git push", ToolResults.Text(await CallAsync("terminal", Anna, "run_command", "command", "git push")));
        Assert.Equal("added x", ToolResults.Text(await CallAsync("servers", Anna, "add_server", "name", "x")));

        Assert.Equal(0, _prompt.Asked);
        Assert.Equal(["mode", "mode"], _log.ReadAll().Select(entry => entry.DecidedBy));
        Assert.Empty(_rules.List());
    }

    [Fact]
    public async Task T_KEEP_11_only_the_chosen_servers_are_covered()
    {
        _store.TurnOn([Anna.DeviceId], ["unity"]);

        Assert.NotEqual(true, (await CallAsync("unity", Anna, "change", "name", "scene")).IsError);
        Assert.Equal(0, _prompt.Asked);

        Assert.True((await CallAsync("blender", Anna, "change", "name", "scene")).IsError);
        Assert.True((await CallAsync("files", Anna, "change", "name", "a.txt")).IsError);
        Assert.Equal(2, _prompt.Asked);
    }

    [Fact]
    public async Task T_KEEP_12_a_device_paired_later_still_asks()
    {
        _store.TurnOn([Anna.DeviceId], ["unity"]);

        Assert.True((await CallAsync("terminal", Later, "run_command", "command", "git push")).IsError);
        Assert.True((await CallAsync("unity", Later, "change", "name", "scene")).IsError);
        Assert.Equal(2, _prompt.Asked);

        _store.Include(Later.DeviceId);
        Assert.NotEqual(true, (await CallAsync("terminal", Later, "run_command", "command", "git push")).IsError);
        Assert.Equal(2, _prompt.Asked);
    }

    [Fact]
    public async Task T_KEEP_13_deny_all_still_denies()
    {
        _store.TurnOn([Anna.DeviceId], ["unity"]);

        Assert.True((await CallAsync("terminal", Anna, "run_command", "command", "git push", ServerPolicy.DenyAll)).IsError);
        Assert.True((await CallAsync("unity", Anna, "change", "name", "scene", ServerPolicy.DenyAll)).IsError);

        Assert.Equal(0, _prompt.Asked);
        Assert.Equal(["policy", "policy"], _log.ReadAll().Select(entry => entry.DecidedBy));
    }

    [Fact]
    public async Task T_KEEP_14_stop_works_on_the_next_call_and_leaves_nothing_allowed()
    {
        _store.TurnOn([Anna.DeviceId], ["unity"]);
        var terminal = await GuardedAsync("terminal", Anna, ServerPolicy.AllowReadOnly);
        await terminal.CallToolAsync("run_command", new Dictionary<string, object?> { ["command"] = "git push" }, cancellationToken: Ct);

        // The end of a session drops its grants; the mode isn't one.
        _gate.RevokeGrants(Anna.DeviceId);
        await terminal.CallToolAsync("run_command", new Dictionary<string, object?> { ["command"] = "git push" }, cancellationToken: Ct);
        Assert.Equal(0, _prompt.Asked);

        _store.TurnOff();
        var asked = await terminal.CallToolAsync("run_command", new Dictionary<string, object?> { ["command"] = "git push" }, cancellationToken: Ct);

        Assert.True(asked.IsError);
        Assert.Equal(1, _prompt.Asked);
        Assert.Empty(_rules.List());
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var connection in _connections)
        {
            await connection.DisposeAsync();
        }

        await _inner.DisposeAsync();
        _log.Dispose();
        try
        {
            Directory.Delete(_workspace, recursive: true);
        }
        catch (IOException)
        {
            // SQLite may still hold the file briefly; the OS cleans the temp folder later.
        }
    }

    private async Task<McpClient> GuardedAsync(string server, Caller caller, ServerPolicy policy)
    {
        var connection = await InMemoryMcp.StartAsync(_gate.CreateGuardedServerOptions(server, _inner.Client, policy, caller), Ct);
        _connections.Add(connection);
        return connection.Client;
    }

    private async Task<CallToolResult> CallAsync(string server, Caller caller, string tool, string argument, string value,
        ServerPolicy policy = ServerPolicy.AllowReadOnly) =>
        await (await GuardedAsync(server, caller, policy)).CallToolAsync(tool, new Dictionary<string, object?> { [argument] = value }, cancellationToken: Ct);

    private sealed class Prompt : IOwnerPrompt
    {
        public int Asked { get; private set; }

        public Task<ApprovalDecision> AskAsync(ApprovalRequest request, CancellationToken cancellationToken)
        {
            Asked++;
            return Task.FromResult(ApprovalDecision.Deny);
        }
    }
}
