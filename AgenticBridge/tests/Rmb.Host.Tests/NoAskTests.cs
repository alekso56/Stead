using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Extensions.Time.Testing;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Rmb.Host.Control;
using Rmb.Host.Core;
using Rmb.Host.Presentation;
using Rmb.Host.Terminal;
using Rmb.RelayClient;
using Rmb.TestSupport;

namespace Rmb.Host.Tests;

/// <summary>DEV-012: running commands without asking. Contract M3g-C1 §1 and §3.</summary>
public sealed class NoAskTests : IAsyncLifetime
{
    private static readonly Caller Anna = new("0123456789abcdef0123456789abcdef", "Anna's laptop");

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
    private readonly string _workspace = Directory.CreateTempSubdirectory("rmb-no-ask-").FullName;
    private readonly FakePrompt _prompt = new();
    private readonly List<InMemoryMcp> _connections = [];
    private readonly List<string> _ran = [];
    private InMemoryMcp _terminal = null!;
    private InMemoryMcp _files = null!;
    private InMemoryMcp _servers = null!;
    private ActivityLog _log = null!;
    private ApprovalRuleStore _rules = null!;
    private ApprovalGate _gate = null!;
    private bool _noAsk;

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
        _servers = await InMemoryMcp.StartAsync(
            InMemoryMcp.ServerWithTools(McpServerTool.Create(
                (string name) => $"Added {name}.",
                new McpServerToolCreateOptions { Name = "add_server", ReadOnly = false })),
            Ct);
        _log = new ActivityLog(Path.Combine(_workspace, "activity.db"), _clock, TimeSpan.FromDays(90));
        _rules = new ApprovalRuleStore(Path.Combine(_workspace, "approval-rules.json"), _clock);
        _gate = new ApprovalGate(_prompt, _log, _clock, TimeSpan.FromMinutes(2), new TerminalGrantScopes(), _rules, () => _noAsk);
    }

    [Fact]
    public async Task T_NOASK_01_while_on_terminal_commands_run_without_asking_and_leave_nothing_behind()
    {
        var terminal = await GuardedAsync("terminal", _terminal);
        _noAsk = true;

        var first = await RunAsync(terminal, "git status");
        var second = await RunAsync(terminal, "Remove-Item -Recurse .\\build; iex 'Get-Date'");

        Assert.NotEqual(true, first.IsError);
        Assert.NotEqual(true, second.IsError);
        Assert.Empty(_prompt.Requests);
        Assert.Equal(["git status", "Remove-Item -Recurse .\\build; iex 'Get-Date'"], _ran);
        Assert.All(_log.ReadAll(), entry =>
        {
            Assert.Equal("allowed", entry.Decision);
            Assert.Equal("mode", entry.DecidedBy);
        });
        Assert.Empty(_rules.List());

        // Turned off: the same command asks again, so the mode left no grant.
        _noAsk = false;
        _prompt.Answers.Enqueue(ApprovalDecision.Deny);
        var denied = await RunAsync(terminal, "git status");

        Assert.True(denied.IsError);
        Assert.Single(_prompt.Requests);
        Assert.Equal(["mode", "mode", "owner"], _log.ReadAll().Select(entry => entry.DecidedBy));
    }

    [Fact]
    public async Task T_NOASK_02_while_on_the_ais_server_changes_run_without_asking()
    {
        var servers = await GuardedAsync("servers", _servers);

        _prompt.Answers.Enqueue(ApprovalDecision.AllowOnce);
        var asked = await AddServerAsync(servers, "first");
        _noAsk = true;
        var unasked = await AddServerAsync(servers, "second");

        Assert.NotEqual(true, asked.IsError);
        Assert.NotEqual(true, unasked.IsError);
        Assert.Single(_prompt.Requests);
        Assert.Equal(["owner", "mode"], _log.ReadAll().Select(entry => entry.DecidedBy));
        Assert.Empty(_rules.List());
    }

    [Fact]
    public async Task T_NOASK_03_while_on_other_servers_still_ask_and_deny_all_still_denies()
    {
        var files = await GuardedAsync("files", _files);
        var deniedTerminal = await GuardedAsync("terminal", _terminal, ServerPolicy.DenyAll);
        _noAsk = true;

        _prompt.Answers.Enqueue(ApprovalDecision.Deny);
        var write = await files.CallToolAsync("write_file", new Dictionary<string, object?> { ["path"] = "a.txt" }, cancellationToken: Ct);
        var command = await RunAsync(deniedTerminal, "git status");

        Assert.True(write.IsError);
        Assert.Equal("files", Assert.Single(_prompt.Requests).Server);
        Assert.True(command.IsError);
        Assert.Empty(_ran);
        Assert.Equal(["owner", "policy"], _log.ReadAll().Select(entry => entry.DecidedBy));
    }

    [Fact]
    public void T_NOASK_10_home_shows_the_mode_and_stop_turns_it_off()
    {
        var engine = new Engine(on: true);
        var home = new HomeViewModel(engine);
        var changed = new List<string?>();
        ((INotifyPropertyChanged)home).PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        Assert.True(home.RunWithoutAsking);
        Assert.Equal("On · runs commands without asking", home.Rows.Single(row => row.Kind == "terminal").StateText);
        Assert.True(home.StopRunWithoutAsking.CanExecute(null));
        Assert.Equal(
            "The AI can run any command as you, and add, change or remove its servers, without asking you. This turns off by itself when the AI disconnects.",
            HomeViewModel.RunWithoutAskingWarning);

        home.StopRunWithoutAsking.Execute(null);

        Assert.Equal([false], engine.Requests);
        Assert.False(home.RunWithoutAsking);
        Assert.Contains(nameof(HomeViewModel.RunWithoutAsking), changed);
        Assert.Equal("On", home.Rows.Single(row => row.Kind == "terminal").StateText);
        Assert.False(home.StopRunWithoutAsking.CanExecute(null));
    }

    [Fact]
    public void T_NOASK_11_activity_says_allowed_without_asking_and_it_is_not_decided_by_you()
    {
        var entry = new ActivityEntry(_clock.GetUtcNow(), Anna.DeviceId, Anna.DeviceName, "terminal", "run_command",
            """{"command":"git status"}""", "allowed", "mode", "ok", 12);
        var activity = new ActivityViewModel(new Engine(on: false) { Activity = [entry] });
        activity.Refresh();

        Assert.Equal("Allowed without asking", Assert.Single(activity.Rows).DecidedByText);

        activity.Filter = ActivityFilter.DecidedByYou;

        Assert.Empty(activity.Rows);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var connection in _connections)
        {
            await connection.DisposeAsync();
        }

        await _terminal.DisposeAsync();
        await _files.DisposeAsync();
        await _servers.DisposeAsync();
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

    private async Task<McpClient> GuardedAsync(string server, InMemoryMcp inner, ServerPolicy policy = ServerPolicy.AllowReadOnly)
    {
        var connection = await InMemoryMcp.StartAsync(_gate.CreateGuardedServerOptions(server, inner.Client, policy, Anna), Ct);
        _connections.Add(connection);
        return connection.Client;
    }

    private static Task<CallToolResult> RunAsync(McpClient client, string command) =>
        client.CallToolAsync("run_command", new Dictionary<string, object?> { ["command"] = command }, cancellationToken: Ct).AsTask();

    private static Task<CallToolResult> AddServerAsync(McpClient client, string name) =>
        client.CallToolAsync("add_server", new Dictionary<string, object?> { ["name"] = name }, cancellationToken: Ct).AsTask();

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

    private sealed class Engine(bool on) : IHostEngine
    {
        public List<bool> Requests { get; } = [];

        public IReadOnlyList<ActivityEntry> Activity { get; init; } = [];

        public HostSnapshot Current { get; private set; } = Snapshot(on);

        public event Action<HostSnapshot>? Changed;

        public bool SetRunWithoutAsking(bool value)
        {
            Requests.Add(value);
            Current = Snapshot(value);
            Changed?.Invoke(Current);
            return value;
        }

        public Task<PairingCode> CreatePairingCodeAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new PairingCode("48210937", DateTimeOffset.UtcNow.AddMinutes(10)));

        public Task PauseAsync() => Task.CompletedTask;

        public void Resume()
        {
        }

        public Task RemoveDeviceAsync(string deviceId) => Task.CompletedTask;

        public Rmb.Host.Discovery.DiscoveryResult Scan() => new([], []);

        public void Share(string id)
        {
        }

        public void Unshare(string id)
        {
        }

        public int ExportActivity(string path) => 0;

        public IReadOnlyList<ActivityEntry> ReadActivity() => Activity;

        public void RemoveRule(string id)
        {
        }

        private static HostSnapshot Snapshot(bool on) => new(
            true, false, [new ConnectedDevice(Anna.DeviceId, Anna.DeviceName)], null,
            [
                new SharedItem("files", "files", "Documents · read only", null),
                new SharedItem("terminal", "terminal", on ? "On · runs commands without asking" : "On", null),
            ],
            [], 0, false, [])
        {
            RunWithoutAsking = on,
        };
    }
}
