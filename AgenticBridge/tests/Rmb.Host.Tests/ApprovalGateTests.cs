using System.Diagnostics;
using Microsoft.Extensions.Time.Testing;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Rmb.Host.Control;
using Rmb.TestSupport;

namespace Rmb.Host.Tests;

/// <summary>S5 and S6: policies, owner approvals and logging in front of a shared server. Contract M2b-C1 §1.2.</summary>
public sealed class ApprovalGateTests : IAsyncLifetime
{
    private const string PlantedToken = "ghp_PlantedTokenValue0123456789abcdefABCD";
    private static readonly Caller Anna = new("0123456789abcdef0123456789abcdef", "Anna's laptop");
    private static readonly TimeSpan ApprovalTimeout = TimeSpan.FromMinutes(2);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero));
    private readonly string _workspace = Directory.CreateTempSubdirectory("rmb-gate-").FullName;
    private readonly FakePrompt _prompt = new();
    private readonly List<InMemoryMcp> _connections = [];
    private InMemoryMcp _inner = null!;
    private ActivityLog _log = null!;
    private ApprovalGate _gate = null!;
    private int _readCalls;
    private int _changeCalls;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _inner = await InMemoryMcp.StartAsync(
            InMemoryMcp.ServerWithTools(
                McpServerTool.Create(
                    (string name) =>
                    {
                        Interlocked.Increment(ref _readCalls);
                        return $"read {name}";
                    },
                    new McpServerToolCreateOptions { Name = "read_thing", ReadOnly = true }),
                McpServerTool.Create(
                    (string value) =>
                    {
                        Interlocked.Increment(ref _changeCalls);
                        return $"changed {value}";
                    },
                    new McpServerToolCreateOptions { Name = "change_thing", ReadOnly = false }),
                McpServerTool.Create(
                    () => new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = "boom" }] },
                    new McpServerToolCreateOptions { Name = "fail_thing", ReadOnly = true })),
            Ct);
        _log = new ActivityLog(Path.Combine(_workspace, "activity.db"), _clock, TimeSpan.FromDays(90));
        _gate = new ApprovalGate(_prompt, _log, _clock, ApprovalTimeout);
    }

    [Fact]
    public async Task T_S5_01_a_read_only_tool_runs_without_asking_under_the_default_policy()
    {
        var client = await GuardedAsync(ServerPolicy.AllowReadOnly);

        var result = await CallAsync(client, "read_thing", ("name", "a"));

        Assert.True(result.IsError != true, ToolResults.Text(result));
        Assert.Equal("read a", ToolResults.Text(result));
        Assert.Empty(_prompt.Requests);
        Assert.Equal(1, _readCalls);
    }

    [Fact]
    public async Task T_S5_02_a_changing_tool_asks_and_allow_once_allows_exactly_one_call()
    {
        var client = await GuardedAsync(ServerPolicy.AllowReadOnly);
        _prompt.Answer = ApprovalDecision.AllowOnce;

        var first = await CallAsync(client, "change_thing", ("value", "v1"));
        var second = await CallAsync(client, "change_thing", ("value", "v2"));

        Assert.Equal("changed v1", ToolResults.Text(first));
        Assert.Equal("changed v2", ToolResults.Text(second));
        Assert.Equal(2, _prompt.Requests.Count);
        var request = _prompt.Requests[0];
        Assert.Equal(Anna, request.Caller);
        Assert.Equal("things", request.Server);
        Assert.Equal("change_thing", request.Tool);
        Assert.Contains("\"value\":\"v1\"", request.Arguments);
    }

    [Fact]
    public async Task T_S5_03_allow_until_disconnect_skips_later_prompts_until_grants_are_revoked()
    {
        var client = await GuardedAsync(ServerPolicy.AllowReadOnly);
        _prompt.Answer = ApprovalDecision.AllowUntilDisconnect;

        await CallAsync(client, "change_thing", ("value", "v1"));
        await CallAsync(client, "change_thing", ("value", "v2"));
        Assert.Single(_prompt.Requests);

        _gate.RevokeGrants(Anna.DeviceId);
        await CallAsync(client, "change_thing", ("value", "v3"));

        Assert.Equal(2, _prompt.Requests.Count);
        Assert.Equal(3, _changeCalls);
    }

    [Fact]
    public async Task T_S5_04_a_denied_call_never_reaches_the_server_and_says_denied()
    {
        var client = await GuardedAsync(ServerPolicy.AllowReadOnly);
        _prompt.Answer = ApprovalDecision.Deny;

        var result = await CallAsync(client, "change_thing", ("value", "v1"));

        Assert.True(result.IsError);
        Assert.Contains("denied", ToolResults.Text(result), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, _changeCalls);
    }

    [Fact]
    public async Task T_S5_05_an_unanswered_approval_is_denied_after_the_timeout()
    {
        var client = await GuardedAsync(ServerPolicy.AllowReadOnly);
        _prompt.Answer = null;

        var call = CallAsync(client, "change_thing", ("value", "v1"));
        Assert.True(await _prompt.Asked.WaitAsync(TimeSpan.FromSeconds(10), Ct), "The owner was never asked");
        _clock.Advance(ApprovalTimeout - TimeSpan.FromSeconds(1));
        await Task.Delay(200, Ct);
        Assert.False(call.IsCompleted, "Denied before the timeout");

        _clock.Advance(TimeSpan.FromSeconds(2));
        var result = await call.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.True(result.IsError);
        Assert.Contains("denied", ToolResults.Text(result), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("timed out", ToolResults.Text(result), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, _changeCalls);
    }

    [Fact]
    public async Task T_S5_06_always_allow_deny_all_and_always_ask_policies()
    {
        var allowAll = await GuardedAsync(ServerPolicy.AlwaysAllow);
        var denyAll = await GuardedAsync(ServerPolicy.DenyAll);
        var askAll = await GuardedAsync(ServerPolicy.AlwaysAsk);
        _prompt.Answer = ApprovalDecision.AllowOnce;

        var allowed = await CallAsync(allowAll, "change_thing", ("value", "v1"));
        Assert.Equal("changed v1", ToolResults.Text(allowed));
        Assert.Empty(_prompt.Requests);

        var denied = await CallAsync(denyAll, "read_thing", ("name", "a"));
        Assert.True(denied.IsError);
        Assert.Contains("denied", ToolResults.Text(denied), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, _readCalls);
        Assert.Empty(_prompt.Requests);

        var asked = await CallAsync(askAll, "read_thing", ("name", "b"));
        Assert.Equal("read b", ToolResults.Text(asked));
        Assert.Single(_prompt.Requests);
    }

    [Fact]
    public async Task T_S5_07_the_tool_list_is_passed_through_unchanged()
    {
        var client = await GuardedAsync(ServerPolicy.DenyAll);

        var guarded = await client.ListToolsAsync(cancellationToken: Ct);
        var original = await _inner.Client.ListToolsAsync(cancellationToken: Ct);

        Assert.Equal(
            original.Select(tool => (tool.Name, tool.ProtocolTool.Annotations?.ReadOnlyHint)).Order(),
            guarded.Select(tool => (tool.Name, tool.ProtocolTool.Annotations?.ReadOnlyHint)).Order());
    }

    [Fact]
    public async Task T_S6_01_every_call_is_logged_with_its_decision_and_result_and_secrets_are_redacted()
    {
        var client = await GuardedAsync(ServerPolicy.AllowReadOnly);

        await CallAsync(client, "read_thing", ("name", PlantedToken));
        _prompt.Answer = ApprovalDecision.AllowOnce;
        await CallAsync(client, "change_thing", ("value", "v1"));
        _prompt.Answer = ApprovalDecision.Deny;
        await CallAsync(client, "change_thing", ("value", "v2"));
        await CallAsync(client, "fail_thing");

        var entries = _log.ReadAll();
        Assert.Equal(4, entries.Count);
        AssertEntry(entries[0], "read_thing", "allowed", "policy", "ok");
        AssertEntry(entries[1], "change_thing", "allowed", "owner", "ok");
        AssertEntry(entries[2], "change_thing", "denied", "owner", "denied");
        AssertEntry(entries[3], "fail_thing", "allowed", "policy", "error");
        Assert.DoesNotContain(PlantedToken, entries[0].Arguments);
        Assert.Contains("[redacted]", entries[0].Arguments);
        Assert.Contains("v1", entries[1].Arguments);
        Assert.All(entries, entry => Assert.Equal(_clock.GetUtcNow(), entry.Time));
    }

    [Fact]
    public async Task T_S6_01_a_timed_out_approval_is_logged_as_denied_by_timeout()
    {
        var client = await GuardedAsync(ServerPolicy.AllowReadOnly);
        _prompt.Answer = null;

        var call = CallAsync(client, "change_thing", ("value", "v1"));
        Assert.True(await _prompt.Asked.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        _clock.Advance(ApprovalTimeout + TimeSpan.FromSeconds(1));
        await call.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        var entry = Assert.Single(_log.ReadAll());
        AssertEntry(entry, "change_thing", "denied", "timeout", "denied");
    }

    [Fact]
    public async Task T_S6_01_a_secret_inside_quotes_in_a_call_is_not_logged()
    {
        // Regression (M2b-C2): the arguments JSON escapes the quote as \u0027, which hid the name "password" from redaction.
        const string Password = "Gate-Planted-Password-1";
        var client = await GuardedAsync(ServerPolicy.AlwaysAllow);

        await CallAsync(client, "change_thing", ("value", $"$p = 'password={Password}'; Write-Output \"token={Password}\""));

        var entry = Assert.Single(_log.ReadAll());
        Assert.DoesNotContain(Password, entry.Arguments);
        Assert.Contains("[redacted]", entry.Arguments);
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

    private async Task<McpClient> GuardedAsync(ServerPolicy policy)
    {
        var connection = await InMemoryMcp.StartAsync(_gate.CreateGuardedServerOptions("things", _inner.Client, policy, Anna), Ct);
        _connections.Add(connection);
        return connection.Client;
    }

    private static Task<CallToolResult> CallAsync(McpClient client, string tool, params (string Name, object? Value)[] arguments) =>
        client.CallToolAsync(tool, arguments.ToDictionary(argument => argument.Name, argument => argument.Value), cancellationToken: Ct).AsTask();

    private static void AssertEntry(ActivityEntry entry, string tool, string decision, string decidedBy, string result)
    {
        Assert.Equal(Anna.DeviceId, entry.DeviceId);
        Assert.Equal(Anna.DeviceName, entry.DeviceName);
        Assert.Equal("things", entry.Server);
        Assert.Equal(tool, entry.Tool);
        Assert.Equal(decision, entry.Decision);
        Assert.Equal(decidedBy, entry.DecidedBy);
        Assert.Equal(result, entry.Result);
        Assert.True(entry.DurationMs >= 0);
    }

    private sealed class FakePrompt : IOwnerPrompt
    {
        public ApprovalDecision? Answer { get; set; }

        public List<ApprovalRequest> Requests { get; } = [];

        public SemaphoreSlim Asked { get; } = new(0);

        public async Task<ApprovalDecision> AskAsync(ApprovalRequest request, CancellationToken cancellationToken)
        {
            lock (Requests)
            {
                Requests.Add(request);
            }

            Asked.Release();
            if (Answer is { } answer)
            {
                return answer;
            }

            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new UnreachableException();
        }
    }
}
