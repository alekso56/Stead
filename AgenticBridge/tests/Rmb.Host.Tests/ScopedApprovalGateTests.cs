using System.Diagnostics;
using Microsoft.Extensions.Time.Testing;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Rmb.Host.Control;
using Rmb.Host.Terminal;
using Rmb.TestSupport;

namespace Rmb.Host.Tests;

/// <summary>DEV-006: grants and rules cover only what the owner saw. Contract M3bF-C1 §2.2.</summary>
public sealed class ScopedApprovalGateTests : IAsyncLifetime
{
    private static readonly Caller Anna = new("0123456789abcdef0123456789abcdef", "Anna's laptop");
    private static readonly Caller Per = new("fedcba9876543210fedcba9876543210", "Per's PC");

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));
    private readonly string _workspace = Directory.CreateTempSubdirectory("rmb-scoped-gate-").FullName;
    private readonly FakePrompt _prompt = new();
    private readonly List<InMemoryMcp> _connections = [];
    private readonly List<string> _ran = [];
    private InMemoryMcp _terminal = null!;
    private InMemoryMcp _files = null!;
    private ActivityLog _log = null!;
    private ApprovalRuleStore _rules = null!;
    private ApprovalGate _gate = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _terminal = await InMemoryMcp.StartAsync(
            InMemoryMcp.ServerWithTools(McpServerTool.Create(
                (string command) =>
                {
                    lock (_ran)
                    {
                        _ran.Add(command);
                    }

                    return $"ran {command}";
                },
                new McpServerToolCreateOptions { Name = "run_command", ReadOnly = false })),
            Ct);
        _files = await InMemoryMcp.StartAsync(
            InMemoryMcp.ServerWithTools(McpServerTool.Create(
                (string path) => $"wrote {path}",
                new McpServerToolCreateOptions { Name = "write_file", ReadOnly = false })),
            Ct);
        _log = new ActivityLog(Path.Combine(_workspace, "activity.db"), _clock, TimeSpan.FromDays(90));
        _rules = new ApprovalRuleStore(Path.Combine(_workspace, "approval-rules.json"), _clock);
        _gate = new ApprovalGate(_prompt, _log, _clock, TimeSpan.FromMinutes(2), new TerminalGrantScopes(), _rules);
    }

    [Fact]
    public async Task T_D6_20_allow_until_disconnect_covers_the_same_command_but_not_others()
    {
        var terminal = await GuardedAsync("terminal", _terminal, Anna);
        _prompt.Answers.Enqueue(ApprovalDecision.AllowUntilDisconnect);

        await RunAsync(terminal, "git status");
        await RunAsync(terminal, "git log --oneline");
        _prompt.Answers.Enqueue(ApprovalDecision.Deny);
        var other = await RunAsync(terminal, "Get-ChildItem");

        Assert.Equal(2, _prompt.Requests.Count);
        Assert.Equal(["git"], _prompt.Requests[0].Scope!.Commands);
        Assert.Equal(["Get-ChildItem"], _prompt.Requests[1].Scope!.Commands);
        Assert.True(other.IsError);
        Assert.Equal(["git status", "git log --oneline"], _ran);
        Assert.Equal(["owner", "grant", "owner"], _log.ReadAll().Select(entry => entry.DecidedBy));
    }

    [Fact]
    public async Task T_D6_21_a_chained_line_needs_every_command_covered()
    {
        var terminal = await GuardedAsync("terminal", _terminal, Anna);
        _prompt.Answers.Enqueue(ApprovalDecision.AllowUntilDisconnect);
        await RunAsync(terminal, "git status");

        _prompt.Answers.Enqueue(ApprovalDecision.AllowUntilDisconnect);
        await RunAsync(terminal, "git status; Remove-Item x");
        await RunAsync(terminal, "Remove-Item y | git add .");

        Assert.Equal(2, _prompt.Requests.Count);
        Assert.Equal(["git", "Remove-Item"], _prompt.Requests[1].Scope!.Commands);
        Assert.Equal(3, _ran.Count);
    }

    [Fact]
    public async Task T_D6_22_a_once_only_line_creates_no_grant_whatever_the_owner_chose()
    {
        var terminal = await GuardedAsync("terminal", _terminal, Anna);
        _prompt.Answers.Enqueue(ApprovalDecision.AllowUntilDisconnect);
        await RunAsync(terminal, "iex 'git status'");
        _prompt.Answers.Enqueue(ApprovalDecision.AllowAlways);
        await RunAsync(terminal, "iex 'git status'");
        _prompt.Answers.Enqueue(ApprovalDecision.AllowOnce);
        await RunAsync(terminal, "iex 'git status'");

        Assert.Equal(3, _prompt.Requests.Count);
        Assert.All(_prompt.Requests, request => Assert.Null(request.Scope));
        Assert.Empty(_rules.List());
        Assert.Equal(3, _ran.Count);
    }

    [Fact]
    public async Task T_D6_23_always_allow_saves_rules_that_outlive_the_session_and_the_gate()
    {
        var terminal = await GuardedAsync("terminal", _terminal, Anna);
        _prompt.Answers.Enqueue(ApprovalDecision.AllowAlways);
        await RunAsync(terminal, "git status | Select-String x");

        _gate.RevokeGrants(Anna.DeviceId);
        var restarted = new ApprovalGate(_prompt, _log, _clock, TimeSpan.FromMinutes(2), new TerminalGrantScopes(),
            new ApprovalRuleStore(Path.Combine(_workspace, "approval-rules.json"), _clock));
        var again = await InMemoryMcp.StartAsync(restarted.CreateGuardedServerOptions("terminal", _terminal.Client, ServerPolicy.AllowReadOnly, Anna), Ct);
        _connections.Add(again);
        await RunAsync(again.Client, "git diff");
        await RunAsync(again.Client, "Select-String y");

        Assert.Single(_prompt.Requests);
        Assert.Equal(["git", "Select-String"], _rules.List().Select(rule => rule.Command));
        Assert.Equal(["owner", "rule", "rule"], _log.ReadAll().Select(entry => entry.DecidedBy));
    }

    [Fact]
    public async Task T_D6_24_rules_belong_to_one_device_and_deny_all_still_wins()
    {
        _rules.Add(Anna, "terminal", "run_command", new GrantScope(["git"]));
        var anna = await GuardedAsync("terminal", _terminal, Anna);
        var per = await GuardedAsync("terminal", _terminal, Per);
        var annaDenied = await GuardedAsync("terminal", _terminal, Anna, ServerPolicy.DenyAll);
        _prompt.Answers.Enqueue(ApprovalDecision.Deny);

        await RunAsync(anna, "git status");
        var perResult = await RunAsync(per, "git status");
        var denied = await RunAsync(annaDenied, "git status");

        Assert.Single(_prompt.Requests);
        Assert.Equal(Per, _prompt.Requests[0].Caller);
        Assert.True(perResult.IsError);
        Assert.True(denied.IsError);
        Assert.Equal(["git status"], _ran);
        Assert.Equal(["rule", "owner", "policy"], _log.ReadAll().Select(entry => entry.DecidedBy));
    }

    [Fact]
    public async Task T_D6_25_other_tools_keep_whole_tool_grants_and_rules()
    {
        var files = await GuardedAsync("files", _files, Anna);
        _prompt.Answers.Enqueue(ApprovalDecision.AllowUntilDisconnect);
        await WriteAsync(files, "a.txt");
        await WriteAsync(files, "b.txt");

        _gate.RevokeGrants(Anna.DeviceId);
        _prompt.Answers.Enqueue(ApprovalDecision.AllowAlways);
        await WriteAsync(files, "c.txt");
        _gate.RevokeGrants(Anna.DeviceId);
        await WriteAsync(files, "d.txt");

        Assert.Equal(2, _prompt.Requests.Count);
        Assert.All(_prompt.Requests, request => Assert.True(request.Scope!.IsWholeTool));
        var rule = Assert.Single(_rules.List());
        Assert.Null(rule.Command);
        Assert.Equal("write_file", rule.Tool);
        Assert.Equal(["owner", "grant", "owner", "rule"], _log.ReadAll().Select(entry => entry.DecidedBy));
    }

    [Fact]
    public async Task T_D6_26_a_gate_without_scopes_or_rules_behaves_as_before()
    {
        var gate = new ApprovalGate(_prompt, _log, _clock, TimeSpan.FromMinutes(2));
        var connection = await InMemoryMcp.StartAsync(gate.CreateGuardedServerOptions("terminal", _terminal.Client, ServerPolicy.AllowReadOnly, Anna), Ct);
        _connections.Add(connection);
        _prompt.Answers.Enqueue(ApprovalDecision.AllowUntilDisconnect);

        await RunAsync(connection.Client, "git status");
        await RunAsync(connection.Client, "Remove-Item x");

        var request = Assert.Single(_prompt.Requests);
        Assert.True(request.Scope!.IsWholeTool);
        Assert.Equal(2, _ran.Count);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var connection in _connections)
        {
            await connection.DisposeAsync();
        }

        await _terminal.DisposeAsync();
        await _files.DisposeAsync();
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

    private async Task<McpClient> GuardedAsync(string server, InMemoryMcp inner, Caller caller, ServerPolicy policy = ServerPolicy.AllowReadOnly)
    {
        var connection = await InMemoryMcp.StartAsync(_gate.CreateGuardedServerOptions(server, inner.Client, policy, caller), Ct);
        _connections.Add(connection);
        return connection.Client;
    }

    private static Task<CallToolResult> RunAsync(McpClient client, string command) =>
        client.CallToolAsync("run_command", new Dictionary<string, object?> { ["command"] = command }, cancellationToken: Ct).AsTask();

    private static Task<CallToolResult> WriteAsync(McpClient client, string path) =>
        client.CallToolAsync("write_file", new Dictionary<string, object?> { ["path"] = path }, cancellationToken: Ct).AsTask();

    private sealed class FakePrompt : IOwnerPrompt
    {
        public Queue<ApprovalDecision> Answers { get; } = new();

        public List<ApprovalRequest> Requests { get; } = [];

        public Task<ApprovalDecision> AskAsync(ApprovalRequest request, CancellationToken cancellationToken)
        {
            lock (Requests)
            {
                Requests.Add(request);
                if (Answers.Count == 0)
                {
                    throw new UnreachableException($"Unexpected approval request for {request.Arguments}");
                }

                return Task.FromResult(Answers.Dequeue());
            }
        }
    }
}
