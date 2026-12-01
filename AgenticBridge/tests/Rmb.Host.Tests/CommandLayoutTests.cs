using System.Text.Json;
using Rmb.Host.Control;
using Rmb.Host.Core;
using Rmb.Host.Presentation;
using Rmb.RelayClient;

namespace Rmb.Host.Tests;

/// <summary>DEV-013: piped commands are shown one step per line. Contract M3h-C4 §4.</summary>
public sealed class CommandLayoutTests
{
    public static TheoryData<string, string> Cases() => new()
    {
        // Pipes and ; start new lines.
        { "a | b | c", "a\n  | b\n  | c" },
        { "Get-Date; Get-Location", "Get-Date\nGet-Location" },
        { "Get-ChildItem   |   Sort-Object Length", "Get-ChildItem\n  | Sort-Object Length" },
        { "Get-ChildItem |\n    Sort-Object", "Get-ChildItem\n  | Sort-Object" },
        { "Get-Date; Get-ChildItem | Out-String", "Get-Date\nGet-ChildItem\n  | Out-String" },

        // Pipes inside script blocks and strings stay where they are.
        { "Get-ChildItem | Where-Object { $_.Length -gt 1 | Out-Null }", "Get-ChildItem\n  | Where-Object { $_.Length -gt 1 | Out-Null }" },
        { "'a | b' | Out-String", "'a | b'\n  | Out-String" },
        { "Get-Date; if ($true) { a | b }", "Get-Date\nif ($true) { a | b }" },

        // Assignments with = lay out their pipeline; others stay as written.
        { "$files = Get-ChildItem | Where-Object Length -gt 1", "$files = Get-ChildItem\n  | Where-Object Length -gt 1" },
        { "$x = Get-Date; Get-Location", "$x = Get-Date\nGet-Location" },
        { "$x += Get-ChildItem | Measure-Object", "$x += Get-ChildItem | Measure-Object" },

        // Unchanged: one step, parse errors, comments, param blocks.
        { "Get-Date", "Get-Date" },
        { "Get-Process -Name 'x'", "Get-Process -Name 'x'" },
        { "if ($true) { a | b }", "if ($true) { a | b }" },
        { "Get-Date |", "Get-Date |" },
        { "Get-Date | Out-String # note", "Get-Date | Out-String # note" },
        { "param($x) Get-Date | Out-String", "param($x) Get-Date | Out-String" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void T_ACT_30_commands_are_laid_out_one_step_per_line(string command, string expected) =>
        Assert.Equal(expected, CommandLayout.Format(command));

    [Fact]
    public void T_ACT_30b_display_details_are_laid_out_only_for_terminal_commands()
    {
        const string Command = "Get-ChildItem -Recurse | Where-Object { $_.Length -gt 1MB } | Select-Object FullName";
        var unity = JsonSerializer.Serialize(new { action = "modify", target = "Avatar | Hips" });
        var activity = new ActivityViewModel(new Engine(
        [
            new(DateTimeOffset.UtcNow, "0123456789abcdef0123456789abcdef", "Anna's laptop", "terminal", "run_command",
                JsonSerializer.Serialize(new { command = Command, workingDirectory = @"D:\Projects\Rover 3D" }), "allowed", "owner", "ok", 5),
            new(DateTimeOffset.UtcNow.AddMinutes(-1), "0123456789abcdef0123456789abcdef", "Anna's laptop", "unitymcp", "manage_gameobject",
                unity, "allowed", "policy", "ok", 5),
        ]));
        activity.Refresh();

        var terminal = activity.Rows[0];
        Assert.Equal(Command, terminal.Details);
        Assert.Equal("Get-ChildItem -Recurse\n  | Where-Object { $_.Length -gt 1MB }\n  | Select-Object FullName", terminal.DisplayDetails);
        var other = activity.Rows[1];
        Assert.Equal(other.Details, other.DisplayDetails);
    }

    private sealed class Engine(IReadOnlyList<ActivityEntry> entries) : IHostEngine
    {
        public HostSnapshot Current { get; } = new(true, false, [], null, [], [], 0, false, []);

        public event Action<HostSnapshot>? Changed
        {
            add { }
            remove { }
        }

        public IReadOnlyList<ActivityEntry> ReadActivity() => entries;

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

        public void RemoveRule(string id)
        {
        }
    }
}
