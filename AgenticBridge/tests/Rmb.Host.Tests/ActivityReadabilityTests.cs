using Rmb.Host.Control;
using Rmb.Host.Core;
using Rmb.Host.Presentation;
using Rmb.RelayClient;

namespace Rmb.Host.Tests;

/// <summary>DEV-011: the owner can read every command in Activity; the Add window's warning fits the kind. Contract M3f-C3 §5.1, §8.</summary>
public sealed class ActivityReadabilityTests
{
    private const string LongCommand =
        "Get-ChildItem -Recurse 'D:\\Projects\\Rover 3D\\Assets' -Filter *.prefab | Where-Object { $_.Length -gt 1MB } | "
        + "Select-Object FullName, Length, LastWriteTime | Sort-Object Length -Descending | Format-Table -AutoSize | Out-String -Width 4096";

    [Fact]
    public void T_ACT_01_rows_keep_the_whole_command_and_the_folder_it_ran_in()
    {
        var t0 = new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);
        var engine = new ActivityEngine(
        [
            Entry(t0, "terminal", "run_command", System.Text.Json.JsonSerializer.Serialize(new { command = LongCommand, workingDirectory = @"D:\Projects\Rover 3D" })),
            Entry(t0.AddMinutes(1), "terminal", "run_command", """{"command":"Get-Date"}"""),
            Entry(t0.AddMinutes(2), "files", "read_file", """{"path":"D:\\Projects\\Rover 3D\\notes.txt","workingDirectory":"C:\\ignored"}"""),
            Entry(t0.AddMinutes(3), "terminal", "run_command", """{"command":"dir","workingDirectory":"""),
        ]);
        var activity = new ActivityViewModel(engine);
        activity.Refresh();

        // Newest first. Arguments cut short by the log's redaction stay as recorded and name no folder.
        var truncated = activity.Rows[0];
        Assert.Equal("""{"command":"dir","workingDirectory":""", truncated.Details);
        Assert.Null(truncated.Folder);

        // Only Terminal commands have a folder.
        var file = activity.Rows[1];
        Assert.Equal(@"D:\Projects\Rover 3D\notes.txt", file.Details);
        Assert.Null(file.Folder);

        var date = activity.Rows[2];
        Assert.Equal("Get-Date", date.Details);
        Assert.Null(date.Folder);

        var long_ = activity.Rows[3];
        Assert.Equal(LongCommand, long_.Details);
        Assert.Equal(@"D:\Projects\Rover 3D", long_.Folder);

        activity.Search = "Rover 3D";
        Assert.Equal(2, activity.Rows.Count);
    }

    [Fact]
    public void T_ADD_27_the_warning_matches_the_kind_of_server()
    {
        var model = new AddServerViewModel(new ActivityEngine([]), null, new ServerProbe(_ => true, _ => true, _ => null));

        Assert.Equal(HomeViewModel.AddedServerWarning, model.Warning);
        model.Kind = ServerKind.Address;
        Assert.Equal(HomeViewModel.AddedAddressWarning, model.Warning);
        Assert.StartsWith("This server runs on this PC with your rights.", HomeViewModel.AddedAddressWarning, StringComparison.Ordinal);
        model.Kind = ServerKind.Program;
        Assert.Equal(HomeViewModel.AddedServerWarning, model.Warning);
    }

    private static ActivityEntry Entry(DateTimeOffset time, string server, string tool, string arguments) =>
        new(time, "0123456789abcdef0123456789abcdef", "Sam's gaming PC", server, tool, arguments, "allowed", "owner", "ok", 5);

    private sealed class ActivityEngine(IReadOnlyList<ActivityEntry> activity) : IHostEngine
    {
        public HostSnapshot Current { get; } = new(true, false, [], null, [], [], 0, false, []);

        public event Action<HostSnapshot>? Changed
        {
            add { }
            remove { }
        }

        public IReadOnlyList<ActivityEntry> ReadActivity() => activity;

        public ServerDraft? GetServerDraft(string name) => null;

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
