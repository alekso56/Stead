using Microsoft.Extensions.Time.Testing;
using Rmb.Host.Control;
using Rmb.Host.Core;
using Rmb.Host.Presentation;
using Rmb.RelayClient;

namespace Rmb.Host.Tests;

/// <summary>DEV-006 texts, rules list, F1 tray watchdog and log. Contract M3bF-C1 §3.1.</summary>
public sealed class HostFixViewModelTests : IDisposable
{
    private static readonly Caller Anna = new("0123456789abcdef0123456789abcdef", "Anna's laptop");

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));
    private readonly string _workspace = Directory.CreateTempSubdirectory("rmb-fix-vm-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task T_D6_30_command_scope_texts_name_the_commands_and_always_allow_answers()
    {
        var approval = Approval("terminal", "run_command", new GrantScope(["git", "Select-String"]));

        Assert.True(approval.CanGrant);
        Assert.Equal("Also covers later git and Select-String commands, nothing else.", approval.ScopeText);
        Assert.Equal("Allow git and Select-String until Anna's laptop disconnects", approval.AllowUntilDisconnectText);
        Assert.Equal("Always allow git and Select-String for Anna's laptop", approval.AllowAlwaysText);
        Assert.True(approval.AllowAlways.CanExecute(null));

        approval.AllowAlways.Execute(null);

        Assert.Equal(ApprovalDecision.AllowAlways, await approval.Result.WaitAsync(TimeSpan.FromSeconds(5), Ct));
    }

    [Fact]
    public void T_D6_31_names_are_joined_in_plain_english()
    {
        Assert.Equal("Always allow git for Anna's laptop", Approval("terminal", "run_command", new GrantScope(["git"])).AllowAlwaysText);
        Assert.Equal(
            "Allow git, Select-String and Get-Date until Anna's laptop disconnects",
            Approval("terminal", "run_command", new GrantScope(["git", "Select-String", "Get-Date"])).AllowUntilDisconnectText);
    }

    [Fact]
    public void T_D6_32_whole_tool_scope_texts_name_the_tool()
    {
        var approval = Approval("files", "write_file", GrantScope.WholeTool);

        Assert.True(approval.CanGrant);
        Assert.Equal("Covers every write_file request from Anna's laptop.", approval.ScopeText);
        Assert.Equal("Allow write_file until Anna's laptop disconnects", approval.AllowUntilDisconnectText);
        Assert.Equal("Always allow write_file for Anna's laptop", approval.AllowAlwaysText);
    }

    [Fact]
    public async Task T_D6_33_a_once_only_request_offers_only_allow_once_and_deny()
    {
        var approval = Approval("terminal", "run_command", null);

        Assert.False(approval.CanGrant);
        Assert.Equal("This request can only be allowed once.", approval.ScopeText);
        Assert.Equal(string.Empty, approval.AllowUntilDisconnectText);
        Assert.Equal(string.Empty, approval.AllowAlwaysText);
        Assert.False(approval.AllowUntilDisconnect.CanExecute(null));
        Assert.False(approval.AllowAlways.CanExecute(null));
        Assert.True(approval.AllowOnce.CanExecute(null));

        approval.AllowOnce.Execute(null);

        Assert.Equal(ApprovalDecision.AllowOnce, await approval.Result.WaitAsync(TimeSpan.FromSeconds(5), Ct));
    }

    [Fact]
    public void T_D6_34_the_rules_list_follows_the_engine_and_remove_calls_it()
    {
        var engine = new RulesEngine(Snapshot([]));
        var rules = new ApprovalRulesViewModel(engine);

        Assert.Equal("Allowed without asking", rules.Heading);
        Assert.True(rules.IsEmpty);
        Assert.Equal("Nothing is allowed without asking.", rules.EmptyText);

        engine.Publish(Snapshot(
        [
            new ApprovalRule("aaaaaaaaaaaa", Anna.DeviceId, Anna.DeviceName, "terminal", "run_command", "git", _clock.GetUtcNow()),
            new ApprovalRule("bbbbbbbbbbbb", Anna.DeviceId, Anna.DeviceName, "files", "write_file", null, _clock.GetUtcNow()),
            new ApprovalRule("cccccccccccc", Anna.DeviceId, Anna.DeviceName, "unity-mcp", "create_gameobject", null, _clock.GetUtcNow()),
        ]));

        Assert.False(rules.IsEmpty);
        Assert.Equal(
            ["git · Terminal · Anna's laptop", "write_file · Files · Anna's laptop", "create_gameobject · unity-mcp · Anna's laptop"],
            rules.Rows.Select(row => row.Text));
        Assert.Equal("bbbbbbbbbbbb", rules.Rows[1].Id);

        rules.Rows[1].Remove.Execute(null);

        Assert.Equal(["bbbbbbbbbbbb"], engine.Removed);
    }

    [Fact]
    public void T_D6_35_activity_names_a_call_allowed_by_a_rule()
    {
        var engine = new RulesEngine(Snapshot([]))
        {
            Activity = [new ActivityEntry(_clock.GetUtcNow(), Anna.DeviceId, Anna.DeviceName, "terminal", "run_command", """{"command":"git status"}""", "allowed", "rule", "ok", 5)],
        };
        var activity = new ActivityViewModel(engine);
        activity.Refresh();

        Assert.Equal("You always allow this", Assert.Single(activity.Rows).DecidedByText);
    }

    [Fact]
    public void T_F1_01_the_tray_watchdog_re_adds_first_and_pauses_sharing_once_after_the_grace_period()
    {
        var watchdog = new TrayWatchdog(_clock, TimeSpan.FromSeconds(30));

        Assert.Equal(TrayAction.None, watchdog.Check(registered: true));
        Assert.Equal(TrayAction.Reregister, watchdog.Check(registered: false));
        _clock.Advance(TimeSpan.FromSeconds(29));
        Assert.Equal(TrayAction.Reregister, watchdog.Check(registered: false));
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(TrayAction.PauseSharing, watchdog.Check(registered: false));
        _clock.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(TrayAction.Reregister, watchdog.Check(registered: false));

        Assert.Equal(TrayAction.None, watchdog.Check(registered: true));
        Assert.Equal(TrayAction.Reregister, watchdog.Check(registered: false));
        _clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(TrayAction.None, watchdog.Check(registered: true));
        _clock.Advance(TimeSpan.FromSeconds(25));
        Assert.Equal(TrayAction.Reregister, watchdog.Check(registered: false));
    }

    [Fact]
    public void T_F1_02_the_log_writes_timed_single_lines_redacts_secrets_and_rolls_over()
    {
        var path = Path.Combine(_workspace, "remote-help.log");
        var log = new RollingLog(path, maxBytes: 400, _clock);

        log.Write("SESSION OPEN 0123 Tls12");
        log.Write("first line\nsecond line");
        log.Write("token=ghp_PlantedTokenValue0123456789abcdefABCD");

        var lines = File.ReadAllLines(path);
        Assert.Equal(3, lines.Length);
        Assert.Equal(_clock.GetUtcNow().ToString("O") + " SESSION OPEN 0123 Tls12", lines[0]);
        Assert.EndsWith(" first line second line", lines[1]);
        Assert.DoesNotContain("ghp_PlantedTokenValue0123456789abcdefABCD", lines[2]);
        Assert.Contains("[redacted]", lines[2]);

        for (var index = 0; index < 20; index++)
        {
            log.Write($"filler line number {index} with some words in it");
        }

        Assert.True(new FileInfo(path).Length <= 400, $"Log is {new FileInfo(path).Length} bytes");
        Assert.True(File.Exists(path + ".1"));
        Assert.True(new FileInfo(path + ".1").Length <= 400);
        Assert.Contains("filler line number 19", File.ReadAllText(path));
    }

    [Fact]
    public void T_F1_03_a_log_that_cannot_be_written_does_not_throw()
    {
        var blocked = Path.Combine(_workspace, "blocked");
        Directory.CreateDirectory(Path.Combine(blocked, "remote-help.log"));
        var log = new RollingLog(Path.Combine(blocked, "remote-help.log"), maxBytes: 1000, _clock);

        log.Write("this cannot be written because a folder has the name");
    }

    public void Dispose() => Directory.Delete(_workspace, recursive: true);

    private ApprovalViewModel Approval(string server, string tool, GrantScope? scope) =>
        new(new ApprovalRequest(Anna, server, tool, """{"command":"git status"}""") { Scope = scope }, TimeSpan.FromMinutes(2), _clock);

    private static HostSnapshot Snapshot(IReadOnlyList<ApprovalRule> rules) =>
        new(true, false, [], null, [], [], 0, false, rules);

    private sealed class RulesEngine(HostSnapshot initial) : IHostEngine
    {
        public HostSnapshot Current { get; private set; } = initial;

        public event Action<HostSnapshot>? Changed;

        public List<string> Removed { get; } = [];

        public IReadOnlyList<ActivityEntry> Activity { get; init; } = [];

        public void Publish(HostSnapshot snapshot)
        {
            Current = snapshot;
            Changed?.Invoke(snapshot);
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

        public void RemoveRule(string id) => Removed.Add(id);
    }
}
