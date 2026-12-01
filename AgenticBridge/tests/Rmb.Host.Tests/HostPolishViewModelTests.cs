using Microsoft.Extensions.Time.Testing;
using Rmb.Host.Control;
using Rmb.Host.Core;
using Rmb.Host.Presentation;
using Rmb.RelayClient;

namespace Rmb.Host.Tests;

/// <summary>DEV-007 approval folder, F7 texts, F8 Terminal on Home, F10 pairing code. Contract M3bG-C1 §1.3, §1.4, §2, §3.1, §4.1.</summary>
public sealed class HostPolishViewModelTests
{
    private const string TerminalOff = "Off · when on, asks you before every command";
    private static readonly Caller Anna = new("0123456789abcdef0123456789abcdef", "Anna's laptop");

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void T_D7_10_the_approval_window_names_the_folder_a_command_runs_in()
    {
        var request = Request("terminal", "run_command", """{"command":"Get-ChildItem"}""") with { WorkingDirectory = @"D:\Share" };

        Assert.Equal(@"Terminal · runs as you in D:\Share", Approval(request).Where);
    }

    [Fact]
    public void T_D7_11_an_unknown_folder_is_said_plainly()
    {
        var request = Request("terminal", "run_command", """{"command":"Get-ChildItem"}""");

        Assert.Null(request.WorkingDirectory);
        Assert.Equal("Terminal · runs as you, folder not known", Approval(request).Where);
    }

    [Fact]
    public void T_D7_12_other_tools_keep_their_where_text()
    {
        Assert.Equal("Files · write a file", Approval(Request("files", "write_file", """{"path":"D:\\Share\\a.txt"}""")).Where);
    }

    [Fact]
    public void T_D7_13_a_terminal_request_without_a_folder_gets_the_default_folder()
    {
        var request = Request("terminal", "run_command", """{"command":"Get-ChildItem"}""") with { Scope = new GrantScope(["Get-ChildItem"]) };

        var described = TerminalApproval.WithWorkingDirectory(request, @"D:\Share");

        Assert.Equal(@"D:\Share", described.WorkingDirectory);
        Assert.Equal(request.Arguments, described.Arguments);
        Assert.Equal(request.Scope, described.Scope);
        Assert.Null(request.WorkingDirectory);
    }

    [Fact]
    public void T_D7_14_relative_and_absolute_folders_are_resolved_like_the_terminal_does()
    {
        var relative = Request("terminal", "run_command", """{"command":"dir","workingDirectory":"sub"}""");
        var absolute = Request("terminal", "run_command", """{"command":"dir","workingDirectory":"C:\\Users\\Per"}""");

        Assert.Equal(@"D:\Share\sub", TerminalApproval.WithWorkingDirectory(relative, @"D:\Share").WorkingDirectory);
        Assert.Equal(@"C:\Users\Per", TerminalApproval.WithWorkingDirectory(absolute, @"D:\Share").WorkingDirectory);
    }

    [Fact]
    public void T_D7_15_cut_or_odd_arguments_give_no_folder_and_other_tools_are_unchanged()
    {
        var cut = Request("terminal", "run_command", """{"command":"Get-ChildItem -Path C:\\Very\\Lo""");
        var odd = Request("terminal", "run_command", """{"command":"dir","workingDirectory":7}""");
        var files = Request("files", "write_file", """{"path":"D:\\Share\\a.txt"}""");

        Assert.Null(TerminalApproval.WithWorkingDirectory(cut, @"D:\Share").WorkingDirectory);
        Assert.Null(TerminalApproval.WithWorkingDirectory(odd, @"D:\Share").WorkingDirectory);
        Assert.Equal(files, TerminalApproval.WithWorkingDirectory(files, @"D:\Share"));
    }

    [Fact]
    public void T_F7_01_first_run_cancel_texts()
    {
        Assert.Equal("Stop setting up?", FirstRunViewModel.CancelTitle);
        Assert.Equal(
            "Nothing is shared until you finish. If you stop now, Remote help closes and asks again the next time you open it.",
            FirstRunViewModel.CancelMessage);
        Assert.Equal("Keep setting up", FirstRunViewModel.KeepSettingUpText);
        Assert.Equal("Close Remote help", FirstRunViewModel.CloseAppText);
    }

    [Fact]
    public void T_F8_01_the_terminal_row_is_a_tick_box_once_someone_handles_it_and_files_is_not()
    {
        var home = new HomeViewModel(new PolishEngine(Snapshot(terminalOn: false)));
        Assert.False(TerminalRow(home).CanToggle);

        home.SetTerminalRequested += _ => Task.CompletedTask;

        Assert.True(TerminalRow(home).CanToggle);
        Assert.True(TerminalRow(home).Toggle.CanExecute(null));
        Assert.False(TerminalRow(home).IsShared);
        Assert.False(home.Rows.Single(row => row.Kind == "files").CanToggle);
    }

    [Fact]
    public async Task T_F8_02_turning_terminal_on_asks_first_then_requests_it()
    {
        var home = new HomeViewModel(new PolishEngine(Snapshot(terminalOn: false)));
        var warnings = new List<string>();
        var requested = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        home.ConfirmShare += warning =>
        {
            warnings.Add(warning);
            return Task.FromResult(true);
        };
        home.SetTerminalRequested += on =>
        {
            requested.TrySetResult(on);
            return Task.CompletedTask;
        };

        TerminalRow(home).Toggle.Execute(null);

        Assert.True(await requested.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct));
        Assert.Equal(
            ["Terminal lets the AI ask to run commands with your rights on this PC. You approve each command before it runs."],
            warnings);
        Assert.Equal(warnings[0], HomeViewModel.TerminalWarning);
    }

    [Fact]
    public async Task T_F8_03_a_declined_warning_leaves_terminal_off()
    {
        var home = new HomeViewModel(new PolishEngine(Snapshot(terminalOn: false)));
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = 0;
        home.ConfirmShare += _ =>
        {
            asked.TrySetResult();
            return Task.FromResult(false);
        };
        home.SetTerminalRequested += _ =>
        {
            requests++;
            return Task.CompletedTask;
        };

        TerminalRow(home).Toggle.Execute(null);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await Task.Delay(100, Ct);

        Assert.Equal(0, requests);
        Assert.True(TerminalRow(home).CanToggle);
    }

    [Fact]
    public async Task T_F8_04_turning_terminal_off_needs_no_confirmation()
    {
        var home = new HomeViewModel(new PolishEngine(Snapshot(terminalOn: true)));
        var confirmations = 0;
        var requested = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        home.ConfirmShare += _ =>
        {
            confirmations++;
            return Task.FromResult(true);
        };
        home.SetTerminalRequested += on =>
        {
            requested.TrySetResult(on);
            return Task.CompletedTask;
        };

        Assert.True(TerminalRow(home).IsShared);
        TerminalRow(home).Toggle.Execute(null);

        Assert.False(await requested.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct));
        Assert.Equal(0, confirmations);
    }

    [Fact]
    public async Task T_F8_05_the_tick_box_is_disabled_while_a_change_is_applied()
    {
        var home = new HomeViewModel(new PolishEngine(Snapshot(terminalOn: true)));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        home.SetTerminalRequested += _ =>
        {
            started.TrySetResult();
            return finish.Task;
        };

        TerminalRow(home).Toggle.Execute(null);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        Assert.False(TerminalRow(home).CanToggle);

        finish.SetResult();
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!TerminalRow(home).CanToggle && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20, Ct);
        }

        Assert.True(TerminalRow(home).CanToggle);
    }

    [Fact]
    public void T_F10_01_the_code_can_be_copied_without_spaces()
    {
        var pairing = new PairingViewModel(_clock);
        Assert.Equal(string.Empty, pairing.CodeToCopy);
        Assert.False(pairing.CanCopyCode);

        var changed = new List<string?>();
        pairing.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
        pairing.ShowCode(new PairingCode("48210937", _clock.GetUtcNow().AddMinutes(10)));

        Assert.Equal("4821 0937", pairing.CodeText);
        Assert.Equal("48210937", pairing.CodeToCopy);
        Assert.True(pairing.CanCopyCode);
        Assert.Contains(nameof(PairingViewModel.CanCopyCode), changed);
    }

    [Fact]
    public void T_F10_02_an_expired_code_cannot_be_copied()
    {
        var pairing = new PairingViewModel(_clock);
        pairing.ShowCode(new PairingCode("48210937", _clock.GetUtcNow().AddMinutes(10)));

        _clock.Advance(TimeSpan.FromMinutes(11));

        Assert.Equal("This code has expired.", pairing.TimeLeftText);
        Assert.False(pairing.CanCopyCode);
    }

    private static ShareRowViewModel TerminalRow(HomeViewModel home) => home.Rows.Single(row => row.Kind == "terminal");

    private static ApprovalRequest Request(string server, string tool, string arguments) => new(Anna, server, tool, arguments);

    private ApprovalViewModel Approval(ApprovalRequest request) => new(request, TimeSpan.FromMinutes(2), _clock);

    private static HostSnapshot Snapshot(bool terminalOn) => new(true, false, [], null,
        [
            new SharedItem("files", "files", "Share · read only", null),
            new SharedItem("terminal", "terminal", terminalOn ? "On" : TerminalOff, null),
        ],
        [], 0, false, []);

    private sealed class PolishEngine(HostSnapshot initial) : IHostEngine
    {
        public HostSnapshot Current { get; } = initial;

#pragma warning disable CS0067 // Not raised: these tests use one snapshot.
        public event Action<HostSnapshot>? Changed;
#pragma warning restore CS0067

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

        public IReadOnlyList<ActivityEntry> ReadActivity() => [];

        public void RemoveRule(string id)
        {
        }
    }
}
