using System.Collections.Specialized;
using Rmb.Host.Control;
using Rmb.Host.Core;
using Rmb.Host.Presentation;
using Rmb.RelayClient;
using Rmb.Tunnel;

namespace Rmb.Host.Tests;

/// <summary>R25: the tool calls between two messages are folded into one line. Contract M3o-C3 §3.</summary>
public sealed class ChatRowsTests
{
    private static readonly ConnectedDevice Anna = new("dev-anna", "Anna's laptop");
    private static readonly DateTimeOffset At = new(2026, 12, 29, 10, 15, 0, TimeSpan.FromHours(1));

    [Fact]
    public void T_FMT_30_calls_between_messages_are_one_closed_line_each()
    {
        using var chat = Open(
            [Ai("a1", 0), Ai("a2", 10), Owner("o1", 20)],
            [Call(1, "terminal"), Call(2, "unity", "run_tests"), Call(7, "terminal"), Call(11, "terminal", "run_command", "git status")]);

        Assert.Equal(["a1", "[3]", "a2", "[1]", "o1"], Shape(chat));
        var first = (ToolGroupViewModel)chat.Rows[1];
        Assert.Equal("3 actions · Terminal, unity", first.Title);
        Assert.Equal("10:16–10:22", first.TimeText);
        Assert.Equal("", first.ProblemText);
        Assert.False(first.IsExpanded);
        Assert.False(first.IsSingle);

        // One call: its own text, as before.
        var second = (ToolGroupViewModel)chat.Rows[3];
        Assert.True(second.IsSingle);
        Assert.Equal("Terminal · run a command · git status", second.Title);
        Assert.Equal("10:26", second.TimeText);
        Assert.Equal(7, chat.Items.Count);
    }

    [Fact]
    public void T_FMT_31_the_closed_line_names_denied_and_failed_calls_and_many_servers()
    {
        using var chat = Open([Ai("a1", 0)],
        [
            Call(1, "terminal") with { Decision = "denied", DecidedBy = "owner", Result = "denied" },
            Call(2, "unity", "x") with { Result = "error" },
            Call(3, "blender", "x") with { Result = "error" },
            Call(4, "files", "read_file"),
            Call(5, "servers", "list_servers"),
        ]);

        var group = Assert.IsType<ToolGroupViewModel>(chat.Rows[1]);
        Assert.Equal("5 actions · Terminal, unity, blender +2", group.Title);
        Assert.Equal("1 denied, 2 failed", group.ProblemText);
    }

    [Fact]
    public void T_FMT_32_a_call_opens_to_its_details_and_outcome()
    {
        using var chat = Open([Ai("a1", 0)],
        [
            Call(1, "terminal") with { Arguments = """{"command":"git add .; git push","workingDirectory":"D:\\Star"}""", DecidedBy = "owner" },
            Call(2, "terminal") with { Decision = "denied", DecidedBy = "timeout", Result = "denied" },
        ]);

        var calls = ((ToolGroupViewModel)chat.Rows[1]).Calls;
        Assert.Equal(2, calls.Count);
        Assert.StartsWith("Terminal · run a command · git add", calls[0].Text);
        Assert.Equal(@"D:\Star", calls[0].Folder);
        Assert.Contains("git push", calls[0].Details);
        Assert.Equal("You allowed once · Done", calls[0].OutcomeText);
        Assert.False(calls[0].HasProblem);
        Assert.False(calls[0].IsExpanded);
        Assert.Equal("No answer in 2 minutes · Denied", calls[1].OutcomeText);
        Assert.True(calls[1].HasProblem);
        Assert.Equal("terminal", calls[1].Activity.Server);
    }

    [Fact]
    public async Task T_FMT_33_what_is_open_stays_open_and_unchanged_rows_are_not_replaced()
    {
        var engine = new Engine([Ai("a1", 0), Ai("a2", 10)], [Call(1, "terminal"), Call(2, "unity", "x"), Call(11, "terminal")]);
        using var chat = new ChatViewModel(engine);
        var group = (ToolGroupViewModel)chat.Rows[1];
        var last = (ToolGroupViewModel)chat.Rows[3];
        group.IsExpanded = true;
        group.Calls[1].IsExpanded = true;
        last.IsExpanded = true;
        var openCall = last.Calls[0];
        openCall.IsExpanded = true;
        var changes = new List<NotifyCollectionChangedAction>();
        ((INotifyCollectionChanged)chat.Rows).CollectionChanged += (_, args) => changes.Add(args.Action);
        var titles = new List<string?>();
        last.PropertyChanged += (_, args) => titles.Add(args.PropertyName);

        // One more call joins the last group: nothing is replaced, its line changes.
        engine.Activity = [.. engine.Activity, Call(12, "unity", "y")];
        await chat.RefreshAsync();
        Assert.Empty(changes);
        Assert.Same(last, chat.Rows[3]);
        Assert.Equal("2 actions · Terminal, unity", last.Title);
        Assert.Contains(nameof(ToolGroupViewModel.Title), titles);
        Assert.True(last.IsExpanded);
        Assert.Same(openCall, last.Calls[0]);
        Assert.True(last.Calls[0].IsExpanded);

        // A new message and a call after it: added at the end only.
        engine.Say(Ai("a3", 20));
        engine.Activity = [.. engine.Activity, Call(21, "terminal")];
        await chat.RefreshAsync();
        Assert.Equal(["a1", "[2]", "a2", "[2]", "a3", "[1]"], Shape(chat));
        Assert.All(changes, change => Assert.Equal(NotifyCollectionChangedAction.Add, change));
        Assert.Same(group, chat.Rows[1]);
        Assert.True(group.IsExpanded && group.Calls[1].IsExpanded);
        Assert.False(((ToolGroupViewModel)chat.Rows[5]).IsExpanded);
    }

    [Fact]
    public void T_FMT_34_long_groups_show_fifty_calls_at_a_time()
    {
        using var chat = Open([Ai("a1", 0)], [.. Enumerable.Range(1, 120).Select(second => Call(0, "terminal") with { Time = At.AddSeconds(second) })]);
        var group = (ToolGroupViewModel)chat.Rows[1];

        Assert.Equal("120 actions · Terminal", group.Title);
        Assert.Equal(50, group.Calls.Count);
        Assert.Equal("Show 50 more", group.MoreText);
        group.ShowMore.Execute(null);
        Assert.Equal(100, group.Calls.Count);
        Assert.Equal("Show 20 more", group.MoreText);
        group.ShowMore.Execute(null);
        Assert.Equal(120, group.Calls.Count);
        Assert.Equal("", group.MoreText);
        Assert.False(group.ShowMore.CanExecute(null));
    }

    [Fact]
    public void T_FMT_35_only_the_ais_words_are_formatted()
    {
        using var chat = Open(
        [
            Ai("a1", 0) with { Text = "**Done**" },
            Ai("a2", 1),
            new ChatEntry("q1", At.AddMinutes(2), ChatFrom.Ai, ChatKind.Question, "Delete `x`?", ChatState.Open),
            Owner("o1", 3) with { Text = "**no** ![x](C:\\a.png)" },
        ], []);

        Assert.NotNull(chat.Items[0].Blocks);
        Assert.Null(chat.Items[1].Blocks);
        Assert.NotNull(chat.Items[2].Blocks);
        Assert.Null(chat.Items[3].Blocks);
        Assert.Equal("**no** ![x](C:\\a.png)", chat.Items[3].Text);
    }

    [Fact]
    public void T_FMT_36_no_messages_means_no_rows_and_choosing_another_pc_starts_closed()
    {
        using var empty = Open([], [Call(1, "terminal")]);
        Assert.Empty(empty.Rows);

        var bob = new ConnectedDevice("dev-bob", "Bob's PC");
        var engine = new Engine([Ai("a1", 0)], [Call(1, "terminal"), Call(1, "terminal") with { DeviceId = "dev-bob" }], bob);
        using var chat = new ChatViewModel(engine);
        ((ToolGroupViewModel)chat.Rows[1]).IsExpanded = true;
        chat.SelectedDeviceId = "dev-bob";
        Assert.Equal(["a1", "[1]"], Shape(chat));
        Assert.False(((ToolGroupViewModel)chat.Rows[1]).IsExpanded);
    }

    [Fact]
    public void T_FMT_37_the_ai_can_name_its_work()
    {
        using var chat = Open([Ai("a1", 0), Ai("a2", 20)],
        [
            Call(1, "terminal"),
            Title(2, "Fixing\u202E the build"), Call(3, "terminal"), Call(4, "unity", "x") with { Decision = "denied", DecidedBy = "owner", Result = "denied" },
            Title(5, "Running the **tests**"), Call(6, "unity", "run_tests"),
            Title(7, "Nothing happened here"),
            Call(21, "terminal"),
        ]);

        Assert.Equal(["a1", "[1]", "[2]", "[1]", "a2", "[1]"], Shape(chat));
        Assert.StartsWith("Terminal · ", ((ToolGroupViewModel)chat.Rows[1]).Title);
        var named = (ToolGroupViewModel)chat.Rows[2];
        Assert.Equal("“Fixing the build” · 2 actions · Terminal, unity", named.Title);
        Assert.Equal("1 denied", named.ProblemText);
        Assert.Equal("“Running the **tests**” · 1 action · unity", ((ToolGroupViewModel)chat.Rows[3]).Title);
        // A message ends the name.
        Assert.StartsWith("Terminal · ", ((ToolGroupViewModel)chat.Rows[5]).Title);
        // Names aren't calls, so the flat list doesn't have them either.
        Assert.Equal(7, chat.Items.Count);
    }

    [Theory]
    [InlineData("""{"title":"cut sh""")]
    [InlineData("""{"title":7}""")]
    [InlineData("{}")]
    [InlineData("[]")]
    public void T_FMT_38_a_damaged_name_is_ignored_but_still_splits_nothing_wrongly(string arguments)
    {
        using var chat = Open([Ai("a1", 0)], [Call(1, "terminal"), Title(2, "x") with { Arguments = arguments }, Call(3, "terminal")]);

        Assert.Equal(["a1", "[2]"], Shape(chat));
        Assert.Equal("2 actions · Terminal", ((ToolGroupViewModel)chat.Rows[1]).Title);
    }

    private static ChatViewModel Open(ChatEntry[] entries, ActivityEntry[] activity) => new(new Engine(entries, activity));

    private static string[] Shape(ChatViewModel chat) => chat.Rows.Select(row => row switch
    {
        ToolGroupViewModel group => $"[{group.Calls.Count}]",
        ChatItemViewModel item => item.Text,
        _ => throw new InvalidOperationException(row.GetType().Name),
    }).ToArray();

    private static ChatEntry Ai(string id, int minute) => new(id, At.AddMinutes(minute), ChatFrom.Ai, ChatKind.Message, id, ChatState.Shown);

    private static ChatEntry Owner(string id, int minute) => new(id, At.AddMinutes(minute), ChatFrom.Owner, ChatKind.Message, id, ChatState.Seen);

    private static ActivityEntry Call(int minute, string server, string tool = "run_command", string command = "x") => new(
        At.AddMinutes(minute), Anna.DeviceId, Anna.Name, server, tool, $$"""{"command":"{{command}}"}""", "allowed", "mode", "ok", 5);

    private static ActivityEntry Title(int minute, string title) => new(
        At.AddMinutes(minute), Anna.DeviceId, Anna.Name, "chat", "set_work_title", $$"""{"title":"{{title}}"}""", "allowed", "chat", "ok", 1);

    private sealed class Engine(ChatEntry[] entries, ActivityEntry[] activity, params ConnectedDevice[] others) : IHostEngine
    {
        private readonly List<ChatEntry> _entries = [.. entries];

        public ActivityEntry[] Activity { get; set; } = activity;

        public HostSnapshot Current => new(true, false, [Anna, .. others], null, [], [], 0, false, [])
        {
            ChatDevices = [Anna.DeviceId, .. others.Select(device => device.DeviceId)],
            PairedDevices = [Anna, .. others],
        };

        public event Action<HostSnapshot>? Changed { add { } remove { } }

        public event Action<ConnectedDevice, ChatEntry>? ChatChanged;

        public void Say(ChatEntry entry)
        {
            _entries.Add(entry);
            ChatChanged?.Invoke(Anna, entry);
        }

        public IReadOnlyList<ChatEntry> ReadChat(string deviceId) => _entries.ToArray();

        public IReadOnlyList<ActivityEntry> ReadActivity() => Activity;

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

        public void RemoveRule(string id)
        {
        }
    }
}
