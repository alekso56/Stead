using Microsoft.Extensions.Time.Testing;
using Rmb.Host.Control;

namespace Rmb.Host.Tests;

/// <summary>DEV-006: "Always allow" rules the owner can see and remove. Contract M3bF-C1 §2.1.</summary>
public sealed class ApprovalRuleStoreTests : IDisposable
{
    private static readonly Caller Anna = new("0123456789abcdef0123456789abcdef", "Anna's laptop");
    private static readonly Caller Per = new("fedcba9876543210fedcba9876543210", "Per's PC");

    private readonly string _workspace = Directory.CreateTempSubdirectory("rmb-rules-").FullName;
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));

    private string RulesPath => Path.Combine(_workspace, "approval-rules.json");

    [Fact]
    public void T_D6_10_a_missing_file_means_no_rules_and_nothing_is_covered()
    {
        var store = new ApprovalRuleStore(RulesPath, _clock);

        Assert.Empty(store.List());
        Assert.False(store.Covers(Anna.DeviceId, "terminal", "run_command", new GrantScope(["git"])));
        Assert.False(store.Covers(Anna.DeviceId, "files", "write_file", GrantScope.WholeTool));
        Assert.False(File.Exists(RulesPath));
    }

    [Fact]
    public void T_D6_11_command_rules_cover_only_their_commands_for_their_device()
    {
        var store = new ApprovalRuleStore(RulesPath, _clock);

        var added = store.Add(Anna, "terminal", "run_command", new GrantScope(["git", "Select-String"]));

        Assert.Equal(["git", "Select-String"], added.Select(rule => rule.Command));
        Assert.All(added, rule =>
        {
            Assert.Matches("^[0-9a-f]{12}$", rule.Id);
            Assert.Equal(Anna.DeviceId, rule.DeviceId);
            Assert.Equal(Anna.DeviceName, rule.DeviceName);
            Assert.Equal("terminal", rule.Server);
            Assert.Equal("run_command", rule.Tool);
            Assert.Equal(_clock.GetUtcNow(), rule.Created);
        });
        Assert.True(store.Covers(Anna.DeviceId, "terminal", "run_command", new GrantScope(["GIT"])));
        Assert.True(store.Covers(Anna.DeviceId, "terminal", "run_command", new GrantScope(["select-string", "git"])));
        Assert.False(store.Covers(Anna.DeviceId, "terminal", "run_command", new GrantScope(["git", "Remove-Item"])));
        Assert.False(store.Covers(Anna.DeviceId, "terminal", "run_command", GrantScope.WholeTool));
        Assert.False(store.Covers(Per.DeviceId, "terminal", "run_command", new GrantScope(["git"])));
        Assert.False(store.Covers(Anna.DeviceId, "terminal", "other_tool", new GrantScope(["git"])));
    }

    [Fact]
    public void T_D6_12_a_whole_tool_rule_covers_every_call_of_that_tool()
    {
        var store = new ApprovalRuleStore(RulesPath, _clock);

        var rule = Assert.Single(store.Add(Anna, "files", "write_file", GrantScope.WholeTool));

        Assert.Null(rule.Command);
        Assert.True(store.Covers(Anna.DeviceId, "files", "write_file", GrantScope.WholeTool));
        Assert.True(store.Covers(Anna.DeviceId, "files", "write_file", new GrantScope(["anything"])));
        Assert.False(store.Covers(Anna.DeviceId, "files", "move", GrantScope.WholeTool));
    }

    [Fact]
    public void T_D6_13_rules_survive_a_restart_and_adding_twice_adds_nothing()
    {
        var first = new ApprovalRuleStore(RulesPath, _clock);
        first.Add(Anna, "terminal", "run_command", new GrantScope(["git"]));
        _clock.Advance(TimeSpan.FromMinutes(1));
        first.Add(Per, "files", "write_file", GrantScope.WholeTool);

        var second = new ApprovalRuleStore(RulesPath, _clock);
        _clock.Advance(TimeSpan.FromMinutes(1));
        var again = second.Add(Anna, "terminal", "run_command", new GrantScope(["Git", "Get-Date"]));

        Assert.Equal(["Get-Date"], again.Select(rule => rule.Command));
        var rules = second.List();
        Assert.Equal(3, rules.Count);
        Assert.Equal(["git", null, "Get-Date"], rules.Select(rule => rule.Command));
        Assert.True(second.Covers(Per.DeviceId, "files", "write_file", GrantScope.WholeTool));
        Assert.Equal(first.List()[0], rules[0]);
    }

    [Fact]
    public void T_D6_14_remove_and_remove_device_take_rules_away_and_raise_changed()
    {
        var store = new ApprovalRuleStore(RulesPath, _clock);
        var changes = 0;
        store.Changed += () => Interlocked.Increment(ref changes);
        var git = Assert.Single(store.Add(Anna, "terminal", "run_command", new GrantScope(["git"])));
        store.Add(Anna, "files", "write_file", GrantScope.WholeTool);
        store.Add(Per, "terminal", "run_command", new GrantScope(["Get-Date"]));

        Assert.True(store.Remove(git.Id));
        Assert.False(store.Remove(git.Id));
        Assert.False(store.Covers(Anna.DeviceId, "terminal", "run_command", new GrantScope(["git"])));
        Assert.Equal(1, store.RemoveDevice(Anna.DeviceId));
        Assert.Equal(["Get-Date"], store.List().Select(rule => rule.Command));
        Assert.Equal(["Get-Date"], new ApprovalRuleStore(RulesPath, _clock).List().Select(rule => rule.Command));
        Assert.Equal(5, changes);
    }

    [Fact]
    public void T_D6_15_a_corrupt_rules_file_is_reported_not_ignored()
    {
        File.WriteAllText(RulesPath, "{ this is not json");

        Assert.Throws<InvalidDataException>(() => new ApprovalRuleStore(RulesPath, _clock));
    }

    public void Dispose() => Directory.Delete(_workspace, recursive: true);
}
