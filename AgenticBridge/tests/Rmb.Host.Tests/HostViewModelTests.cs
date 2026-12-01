using System.ComponentModel;
using Microsoft.Extensions.Time.Testing;
using Rmb.Host.Control;
using Rmb.Host.Core;
using Rmb.Host.Presentation;
using Rmb.RelayClient;

namespace Rmb.Host.Tests;

/// <summary>S3, S14, D4–D6, S2, S5, S6, N7: the Host's screen logic and texts. Contract M3b-C1 §2.1.</summary>
public sealed class HostViewModelTests
{
    private static readonly ConnectedDevice Anna = new("0123456789abcdef0123456789abcdef", "Anna's laptop");
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public void T_S3_01_the_tray_state_follows_the_most_important_condition()
    {
        Assert.Equal(TrayState.NotSharing, TrayStates.From(Snapshot(relayOnline: false)));
        Assert.Equal(TrayState.NotSharing, TrayStates.From(Snapshot(paused: true)));
        Assert.Equal(TrayState.Ready, TrayStates.From(Snapshot()));
        Assert.Equal(TrayState.Connected, TrayStates.From(Snapshot(sessions: [Anna])));
        Assert.Equal(TrayState.WaitingForYou, TrayStates.From(Snapshot(sessions: [Anna], pendingApprovals: 1)));
        Assert.Equal(TrayState.WaitingForYou, TrayStates.From(Snapshot(pairingRequestOpen: true)));

        Assert.Equal("Not sharing", TrayStates.Tooltip(Snapshot(paused: true)));
        Assert.Equal("Ready: nobody connected", TrayStates.Tooltip(Snapshot()));
        Assert.Equal("AI connected: Anna's laptop", TrayStates.Tooltip(Snapshot(sessions: [Anna])));
        Assert.Equal("Waiting for you", TrayStates.Tooltip(Snapshot(pendingApprovals: 2)));
    }

    [Fact]
    public void T_S14_01_first_run_shows_the_three_notices_and_continues_only_when_all_are_ticked()
    {
        var firstRun = new FirstRunViewModel();
        var completed = false;
        firstRun.Completed += () => completed = true;

        Assert.Equal(3, firstRun.Notices.Count);
        Assert.Contains("agree", firstRun.Notices[0].Title + firstRun.Notices[0].Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Anthropic", firstRun.Notices[1].Text);
        Assert.Contains("OpenAI", firstRun.Notices[1].Text);
        Assert.Contains("misled", firstRun.Notices[1].Text);
        Assert.Contains("90 days", firstRun.Notices[2].Text);
        Assert.Contains("passwords", firstRun.Notices[2].Text, StringComparison.OrdinalIgnoreCase);
        Assert.False(firstRun.Next.CanExecute(null));
        Assert.Equal("3 points still need a tick.", firstRun.RemainingText);

        firstRun.Notices[0].IsTicked = true;
        firstRun.Notices[1].IsTicked = true;
        Assert.Equal("1 point still needs a tick.", firstRun.RemainingText);
        Assert.False(firstRun.Next.CanExecute(null));

        firstRun.Notices[2].IsTicked = true;
        Assert.True(firstRun.Next.CanExecute(null));
        firstRun.Next.Execute(null);
        Assert.True(completed);
    }

    [Fact]
    public void T_N7_09_home_shows_status_actions_and_what_is_shared()
    {
        var engine = new FakeEngine(Snapshot(sessions: [Anna], shared:
        [
            new SharedItem("files", "files", "Documents, Pictures · read only", null),
            new SharedItem("terminal", "terminal", "Off · when on, asks you before every command", null),
            new SharedItem("unity-mcp", "configured", "From Claude Desktop", "start the Unity editor first"),
        ]));
        var home = new HomeViewModel(engine);

        Assert.Equal("Sharing is on", home.Title);
        Assert.Contains("Anna's laptop", home.Subtitle);
        Assert.Equal("Pause sharing", home.PauseOrResumeLabel);
        Assert.True(home.LetSomeoneConnect.CanExecute(null));
        Assert.Equal("Documents, Pictures · read only", Assert.Single(home.Rows, row => row.Name == "files").StateText);
        Assert.Contains("start the Unity editor first", Assert.Single(home.Rows, row => row.Name == "unity-mcp").StateText);

        home.PauseOrResume.Execute(null);
        Assert.Equal(1, engine.Pauses);

        var changed = new List<string?>();
        home.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        engine.Publish(Snapshot(paused: true));
        Assert.Equal("Sharing is paused", home.Title);
        Assert.Equal("Resume sharing", home.PauseOrResumeLabel);
        Assert.False(home.LetSomeoneConnect.CanExecute(null));
        Assert.Contains(nameof(HomeViewModel.Title), changed);
        home.PauseOrResume.Execute(null);
        Assert.Equal(1, engine.Resumes);

        engine.Publish(Snapshot(relayOnline: false));
        Assert.Equal("Not connected to the relay", home.Title);
        Assert.False(home.LetSomeoneConnect.CanExecute(null));
    }

    [Fact]
    public async Task T_D6_01_sharing_a_discovered_server_needs_the_warning_confirmed_first()
    {
        var engine = new FakeEngine(Snapshot(discovered:
        [
            new DiscoveredItem("aaaaaaaaaaaa", "unity-mcp", ["Claude Desktop", "Claude Code"], false, null),
            new DiscoveredItem("bbbbbbbbbbbb", "github", ["VS Code"], true, null),
        ]));
        var home = new HomeViewModel(engine);
        var warnings = new List<string>();
        var answer = false;
        home.ConfirmShare += text =>
        {
            warnings.Add(text);
            return Task.FromResult(answer);
        };
        var unity = Assert.Single(home.Rows, row => row.Name == "unity-mcp");
        var github = Assert.Single(home.Rows, row => row.Name == "github");

        Assert.Equal("From Claude Desktop, Claude Code", unity.SourcesText);
        Assert.True(unity.CanToggle);
        Assert.False(unity.IsShared);
        unity.Toggle.Execute(null);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal("unity-mcp runs with your rights and can reach your local network.", Assert.Single(warnings));
        Assert.Empty(engine.SharedIds);

        answer = true;
        unity.Toggle.Execute(null);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(["aaaaaaaaaaaa"], engine.SharedIds);

        github.Toggle.Execute(null);
        Assert.Equal(["bbbbbbbbbbbb"], engine.UnsharedIds);
        Assert.Equal(2, warnings.Count);
    }

    [Fact]
    public async Task T_S2_05_the_pairing_screen_shows_the_code_the_number_and_counts_down()
    {
        var pairing = new PairingViewModel(_clock);

        pairing.ShowCode(new PairingCode("48210937", _clock.GetUtcNow().AddMinutes(10)));
        Assert.Equal("4821 0937", pairing.CodeText);
        Assert.Equal("10:00 left", pairing.TimeLeftText);
        _clock.Advance(TimeSpan.FromSeconds(19));
        Assert.Equal("9:41 left", pairing.TimeLeftText);

        var answer = pairing.ShowRequestAsync(new PairingRequest(Anna.DeviceId, Anna.Name, "381274"), TimeSpan.FromMinutes(2), TestContext.Current.CancellationToken);
        Assert.Equal("Anna's laptop wants to connect", pairing.RequestTitle);
        Assert.Equal("381 274", pairing.NumberText);
        Assert.Equal("Denies by itself in 2:00", pairing.DeniesInText);
        _clock.Advance(TimeSpan.FromSeconds(8));
        Assert.Equal("Denies by itself in 1:52", pairing.DeniesInText);
        pairing.Accept.Execute(null);
        Assert.True(await answer.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));

        var timedOut = pairing.ShowRequestAsync(new PairingRequest(Anna.DeviceId, Anna.Name, "000123"), TimeSpan.FromMinutes(2), TestContext.Current.CancellationToken);
        Assert.Equal("000 123", pairing.NumberText);
        _clock.Advance(TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(1));
        Assert.False(await timedOut.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task T_S5_11_the_approval_screen_says_what_will_happen_and_returns_the_owners_choice()
    {
        var command = new ApprovalViewModel(
            new ApprovalRequest(new Caller(Anna.DeviceId, Anna.Name), "terminal", "run_command", """{"command":"Get-ChildItem C:\\Users\\Per\\Downloads"}"""),
            TimeSpan.FromMinutes(2), _clock);
        var write = new ApprovalViewModel(
            new ApprovalRequest(new Caller(Anna.DeviceId, Anna.Name), "files", "write_file", """{"path":"C:\\Users\\Per\\notes.txt","content":"x"}"""),
            TimeSpan.FromMinutes(2), _clock);
        var other = new ApprovalViewModel(
            new ApprovalRequest(new Caller(Anna.DeviceId, Anna.Name), "unity-mcp", "create_gameobject", """{"name":"Cube"}"""),
            TimeSpan.FromMinutes(2), _clock);

        Assert.Equal("Anna's laptop wants to run a command", command.Title);
        Assert.StartsWith("Terminal", command.Where);
        Assert.Equal(@"Get-ChildItem C:\Users\Per\Downloads", command.Details);
        Assert.Equal("Anna's laptop wants to change a file", write.Title);
        Assert.Equal(@"C:\Users\Per\notes.txt", write.Details);
        Assert.Equal("Anna's laptop wants to use create_gameobject", other.Title);
        Assert.Contains("unity-mcp", other.Where);
        Assert.Contains("Cube", other.Details);
        Assert.Equal("Denies by itself in 2:00", command.DeniesInText);

        command.AllowUntilDisconnect.Execute(null);
        write.Deny.Execute(null);
        Assert.Equal(ApprovalDecision.AllowUntilDisconnect, await command.Result.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.Equal(ApprovalDecision.Deny, await write.Result.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));

        _clock.Advance(TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(1));
        Assert.Equal(ApprovalDecision.Deny, await other.Result.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void T_S3_02_the_banner_shows_exactly_while_someone_is_connected()
    {
        var engine = new FakeEngine(Snapshot());
        var banner = new BannerViewModel(engine);

        Assert.False(banner.IsVisible);
        engine.Publish(Snapshot(sessions: [Anna]));
        Assert.True(banner.IsVisible);
        Assert.Equal("AI connected: Anna's laptop", banner.Text);

        banner.Disconnect.Execute(null);
        Assert.Equal(1, engine.Pauses);
        engine.Publish(Snapshot(paused: true));
        Assert.False(banner.IsVisible);
    }

    [Fact]
    public void T_S6_07_activity_lists_newest_first_in_plain_words_and_can_be_filtered_and_exported()
    {
        var t0 = _clock.GetUtcNow();
        var engine = new FakeEngine(Snapshot())
        {
            Activity =
            [
                Entry(t0, "files", "read_file", """{"path":"C:\\Docs\\budget.xlsx"}""", "allowed", "policy", "ok"),
                Entry(t0.AddMinutes(1), "terminal", "run_command", """{"command":"Remove-Item C:\\Desk\\*"}""", "denied", "owner", "denied"),
                Entry(t0.AddMinutes(2), "files", "write_file", """{"path":"C:\\Docs\\notes.txt"}""", "denied", "timeout", "denied"),
                Entry(t0.AddMinutes(3), "terminal", "run_command", """{"command":"Get-ChildItem"}""", "allowed", "owner", "ok"),
                Entry(t0.AddMinutes(4), "terminal", "run_command", """{"command":"dir"}""", "allowed", "grant", "error"),
            ],
        };
        var activity = new ActivityViewModel(engine);
        activity.Refresh();

        Assert.Equal(5, activity.Rows.Count);
        Assert.Equal(t0.AddMinutes(4), activity.Rows[0].When);
        Assert.Equal(("Terminal · run a command", "dir", "You allowed until disconnect", "Failed"), Row(activity.Rows[0]));
        Assert.Equal(("Terminal · run a command", "Get-ChildItem", "You allowed once", "Done"), Row(activity.Rows[1]));
        Assert.Equal(("Files · write a file", @"C:\Docs\notes.txt", "No answer in 2 minutes", "Denied"), Row(activity.Rows[2]));
        Assert.Equal(("Terminal · run a command", @"Remove-Item C:\Desk\*", "You denied", "Denied"), Row(activity.Rows[3]));
        Assert.Equal(("Files · read a file", @"C:\Docs\budget.xlsx", "Allowed by your settings", "Done"), Row(activity.Rows[4]));

        activity.Filter = ActivityFilter.DecidedByYou;
        Assert.Equal(3, activity.Rows.Count);
        activity.Filter = ActivityFilter.Denied;
        Assert.Equal(2, activity.Rows.Count);
        activity.Filter = ActivityFilter.All;
        activity.Search = "budget";
        Assert.Equal("Files · read a file", Assert.Single(activity.Rows).What);

        Assert.Equal(5, activity.Export(@"C:\Temp\activity.csv"));
        Assert.Equal(@"C:\Temp\activity.csv", engine.ExportedTo);
    }

    private static (string, string, string, string) Row(ActivityRowViewModel row) => (row.What, row.Details, row.DecidedByText, row.ResultText);

    private static ActivityEntry Entry(DateTimeOffset time, string server, string tool, string arguments, string decision, string decidedBy, string result) =>
        new(time, Anna.DeviceId, Anna.Name, server, tool, arguments, decision, decidedBy, result, 5);

    private static HostSnapshot Snapshot(
        bool relayOnline = true, bool paused = false, IReadOnlyList<ConnectedDevice>? sessions = null, int pendingApprovals = 0,
        bool pairingRequestOpen = false, IReadOnlyList<SharedItem>? shared = null, IReadOnlyList<DiscoveredItem>? discovered = null) =>
        new(relayOnline, paused, sessions ?? [], null, shared ?? [], discovered ?? [], pendingApprovals, pairingRequestOpen, []);

    private sealed class FakeEngine(HostSnapshot initial) : IHostEngine
    {
        public HostSnapshot Current { get; private set; } = initial;

        public event Action<HostSnapshot>? Changed;

        public int Pauses { get; private set; }

        public int Resumes { get; private set; }

        public List<string> SharedIds { get; } = [];

        public List<string> UnsharedIds { get; } = [];

        public IReadOnlyList<ActivityEntry> Activity { get; init; } = [];

        public string? ExportedTo { get; private set; }

        public void Publish(HostSnapshot snapshot)
        {
            Current = snapshot;
            Changed?.Invoke(snapshot);
        }

        public Task<PairingCode> CreatePairingCodeAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new PairingCode("48210937", DateTimeOffset.UtcNow.AddMinutes(10)));

        public Task PauseAsync()
        {
            Pauses++;
            return Task.CompletedTask;
        }

        public void Resume() => Resumes++;

        public Task RemoveDeviceAsync(string deviceId) => Task.CompletedTask;

        public Rmb.Host.Discovery.DiscoveryResult Scan() => new([], []);

        public void Share(string id) => SharedIds.Add(id);

        public void Unshare(string id) => UnsharedIds.Add(id);

        public int ExportActivity(string path)
        {
            ExportedTo = path;
            return Activity.Count;
        }

        public IReadOnlyList<ActivityEntry> ReadActivity() => Activity;

        public void RemoveRule(string id)
        {
        }
    }
}
