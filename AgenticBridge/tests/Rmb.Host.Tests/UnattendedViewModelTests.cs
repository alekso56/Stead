using Rmb.Host.Control;
using Rmb.Host.Core;
using Rmb.Host.Presentation;
using Rmb.RelayClient;

namespace Rmb.Host.Tests;

/// <summary>S20: the owner always sees that commands run without asking, and can stop it. Contract M3n-C1 §3.2, §3.3.</summary>
public sealed class UnattendedViewModelTests
{
    private static readonly ConnectedDevice Anna = new("0123456789abcdef0123456789abcdef", "Anna's laptop");
    private static readonly ConnectedDevice Later = new("fedcba9876543210fedcba9876543210", "New laptop");

    [Fact]
    public void T_KEEP_20_home_names_everything_that_runs_without_asking()
    {
        var home = new HomeViewModel(new Engine(On(["files", "unity", "found"])));

        Assert.Equal("On · always runs commands without asking", State(home, "terminal"));
        Assert.Equal("Projects · read and write · changes run without asking", State(home, "files"));
        Assert.EndsWith(" · runs without asking", State(home, "unity"));
        Assert.EndsWith(" · runs without asking", State(home, "found"));
        Assert.DoesNotContain("without asking", State(home, "blender"));
        Assert.True(home.RunWithoutAsking);
        Assert.Equal(
            "Anyone using a paired AI PC can run any command on this PC, at any time, without asking. This stays on after a disconnect and a restart. Use it only on a PC you could set up again from scratch.",
            HomeViewModel.UnattendedWarning);
        Assert.Equal("Stays on after a disconnect and a restart, for the AI PCs paired now.", HomeViewModel.UnattendedHint);
    }

    [Fact]
    public void T_KEEP_21_a_policy_from_the_settings_file_is_shown_too()
    {
        var home = new HomeViewModel(new Engine(Off() with { AlwaysAllowed = ["terminal", "unity", "files"] }));

        Assert.Equal("On · runs without asking (set in the settings file)", State(home, "terminal"));
        Assert.EndsWith(" · runs without asking (set in the settings file)", State(home, "unity"));
        Assert.EndsWith(" · runs without asking (set in the settings file)", State(home, "files"));
        Assert.DoesNotContain("without asking", State(home, "blender"));
        Assert.False(home.RunWithoutAsking);
    }

    [Fact]
    public void T_KEEP_22_stop_ends_it_with_nobody_connected()
    {
        var engine = new Engine(On(["unity"]));
        var home = new HomeViewModel(engine);
        Assert.True(home.StopRunWithoutAsking.CanExecute(null));

        home.StopRunWithoutAsking.Execute(null);

        Assert.Equal(["set False"], engine.Requests);
        Assert.False(home.RunWithoutAsking);
        Assert.Equal("On", State(home, "terminal"));
        Assert.DoesNotContain("without asking", State(home, "unity"));
        Assert.Empty(home.AskingDevices);
    }

    [Fact]
    public async Task T_KEEP_23_a_device_paired_later_is_listed_and_included_only_after_the_warning()
    {
        var engine = new Engine(On([]) with { PairedDevices = [Anna, Later] });
        var home = new HomeViewModel(engine);
        var item = Assert.Single(home.AskingDevices);
        Assert.Equal("New laptop still asks you", item.Text);
        Assert.Equal("Include New laptop", item.IncludeText);

        var answer = false;
        var warnings = new List<string>();
        home.ConfirmShare += warning =>
        {
            warnings.Add(warning);
            return Task.FromResult(answer);
        };
        item.Include.Execute(null);
        await Task.Yield();
        Assert.Empty(engine.Requests);

        answer = true;
        item.Include.Execute(null);
        await Task.Yield();
        Assert.Equal([$"include {Later.DeviceId}"], engine.Requests);
        Assert.Equal([HomeViewModel.UnattendedWarning, HomeViewModel.UnattendedWarning], warnings);

        engine.Show(On([]) with { PairedDevices = [Anna, Later], Unattended = new UnattendedMode([Anna.DeviceId, Later.DeviceId], []) });
        Assert.Empty(home.AskingDevices);
        engine.Show(Off() with { PairedDevices = [Anna, Later] });
        Assert.Empty(home.AskingDevices);
    }

    [Fact]
    public void T_KEEP_24_while_paused_home_says_that_resume_starts_it_again()
    {
        var engine = new Engine(On([]));
        var home = new HomeViewModel(engine);
        var changed = new List<string?>();
        home.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
        Assert.Equal(string.Empty, home.ResumeNote);

        engine.Show(On([]) with { SharingPaused = true });
        Assert.Equal("When you resume, commands run without asking again.", home.ResumeNote);
        Assert.Contains(nameof(HomeViewModel.ResumeNote), changed);

        engine.Show(Off() with { SharingPaused = true });
        Assert.Equal(string.Empty, home.ResumeNote);
    }

    [Fact]
    public void T_KEEP_25_the_tray_says_so_first_connected_or_not()
    {
        Assert.Equal("Runs without asking · Ready: nobody connected", TrayStates.Tooltip(On([])));
        Assert.Equal("Runs without asking · AI connected: Anna's laptop", TrayStates.Tooltip(On([]) with { Sessions = [Anna] }));
        Assert.Equal("Runs without asking · Not sharing", TrayStates.Tooltip(On([]) with { SharingPaused = true }));
        Assert.Equal("Ready: nobody connected", TrayStates.Tooltip(Off()));
        // For one connection only (M3g) the tooltip is as before.
        Assert.Equal("AI connected: Anna's laptop", TrayStates.Tooltip(Off() with { RunWithoutAsking = true, Sessions = [Anna] }));
    }

    private static string State(HomeViewModel home, string name) => home.Rows.Single(row => row.Name == name).StateText;

    private static HostSnapshot On(string[] servers) => Snapshot("On · always runs commands without asking") with
    {
        RunWithoutAsking = true,
        Unattended = new UnattendedMode([Anna.DeviceId], servers),
    };

    private static HostSnapshot Off() => Snapshot("On");

    private static HostSnapshot Snapshot(string terminal) => new(
        true, false, [], null,
        [
            new SharedItem("files", "files", "Projects · read and write", null),
            new SharedItem("terminal", "terminal", terminal, null),
            new SharedItem("unity", "added", "Shared", null) { Origin = "owner" },
            new SharedItem("blender", "configured", "Local command", null) { Origin = "settings" },
        ],
        [new DiscoveredItem("id1", "found", ["Claude Desktop"], true, null)], 0, false, [])
    {
        PairedDevices = [Anna],
    };

    private sealed class Engine(HostSnapshot current) : IHostEngine
    {
        public List<string> Requests { get; } = [];

        public HostSnapshot Current { get; private set; } = current;

        public event Action<HostSnapshot>? Changed;

        public void Show(HostSnapshot snapshot)
        {
            Current = snapshot;
            Changed?.Invoke(snapshot);
        }

        public bool SetRunWithoutAsking(bool on)
        {
            Requests.Add($"set {on}");
            Show(Off());
            return on;
        }

        public void IncludeUnattended(string deviceId) => Requests.Add($"include {deviceId}");

        public Task<PairingCode> CreatePairingCodeAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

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

        public IReadOnlyList<ActivityEntry> ReadActivity() => [];

        public void RemoveRule(string id)
        {
        }
    }
}
