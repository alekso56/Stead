using Rmb.Host.Control;
using Rmb.Host.Core;
using Rmb.Host.Presentation;
using Rmb.RelayClient;
using Rmb.Tunnel;

namespace Rmb.Host.Tests;

/// <summary>FS §3.8 Chat page and D7. Contract M3j-C1 §6.2.</summary>
public sealed class ChatViewModelTests
{
    private static readonly ConnectedDevice Anna = new("dev-anna", "Anna's laptop");
    private static readonly ConnectedDevice Bob = new("dev-bob", "Bob's PC");
    private static readonly DateTimeOffset At = new(2026, 12, 7, 14, 2, 0, TimeSpan.FromHours(1));

    [Fact]
    public void T_CHAT_30_the_note_and_empty_text_are_fixed()
    {
        Assert.Equal(
            "The AI can be wrong or misled. It can't approve anything here and never needs your passwords. What you write goes to the AI and its provider (Anthropic or OpenAI) and is kept for 90 days.",
            ChatViewModel.Note);
        Assert.Equal("No messages yet. When the AI writes to you, it shows here.", ChatViewModel.EmptyText);
    }

    [Fact]
    public void T_CHAT_31_only_connected_paired_devices_are_listed_and_the_first_is_selected()
    {
        // User, 2026-12-07: "only the connected ones".
        var carol = new ConnectedDevice("dev-carol", "Carol's PC");
        var engine = new ChatEngine(Snapshot([Anna, Bob], chatDevices: ["dev-bob"], paired: [carol, Bob, Anna]));
        using var chat = new ChatViewModel(engine);

        // Carol is paired but not connected: not listed.
        Assert.Equal(
        [
            new ChatDeviceViewModel("dev-anna", "Anna's laptop", true, false, 0),
            new ChatDeviceViewModel("dev-bob", "Bob's PC", true, true, 0),
        ], chat.Devices);
        Assert.Equal("dev-anna", chat.SelectedDeviceId);

        var hello = new ChatEntry("b1", At, ChatFrom.Ai, ChatKind.Message, "Hello from Bob's AI", ChatState.Shown);
        engine.Chat["dev-bob"] = [hello];
        engine.RaiseChat(Bob, hello);
        Assert.Equal(1, chat.UnreadTotal);

        // Anna disconnects: she leaves the list and the first device is selected.
        engine.Publish(Snapshot([Bob], chatDevices: ["dev-bob"], paired: [carol, Bob, Anna]));
        Assert.Equal(["dev-bob"], chat.Devices.Select(device => device.DeviceId));
        Assert.Equal("dev-bob", chat.SelectedDeviceId);

        // Bob disconnects too: nothing is listed or selected, and his unread count goes with him.
        engine.Publish(Snapshot([], chatDevices: [], paired: [carol, Bob, Anna]));
        Assert.Empty(chat.Devices);
        Assert.Null(chat.SelectedDeviceId);
        Assert.Empty(chat.Items);
        Assert.Equal(0, chat.UnreadTotal);

        // Bob connects again: listed with unread 0 and his stored history.
        engine.Publish(Snapshot([Bob], chatDevices: ["dev-bob"], paired: [carol, Bob, Anna]));
        Assert.Equal([new ChatDeviceViewModel("dev-bob", "Bob's PC", true, true, 0)], chat.Devices);
        Assert.Equal("Hello from Bob's AI", Assert.Single(chat.Items).Text);

        // A session for a device that isn't paired is never listed, and chat events from devices
        // that aren't listed change nothing.
        var dave = new ConnectedDevice("dev-dave", "Dave's PC");
        engine.Publish(Snapshot([dave, Bob], chatDevices: ["dev-dave", "dev-bob"], paired: [Bob]));
        engine.RaiseChat(dave, new ChatEntry("d1", At, ChatFrom.Ai, ChatKind.Message, "Hi", ChatState.Shown));
        engine.RaiseChat(Anna, new ChatEntry("a1", At, ChatFrom.Ai, ChatKind.Message, "Hi", ChatState.Shown));
        Assert.Equal(["dev-bob"], chat.Devices.Select(device => device.DeviceId));
        Assert.Equal(0, chat.UnreadTotal);
    }

    [Fact]
    public void T_CHAT_32_items_map_entries_and_tool_calls_with_headers_states_and_answerable_questions()
    {
        var engine = new ChatEngine(Snapshot([Anna], chatDevices: ["dev-anna"]))
        {
            Chat =
            {
                ["dev-anna"] =
                [
                    new ChatEntry("a1", At, ChatFrom.Ai, ChatKind.Message, "I'm going to tidy Downloads.", ChatState.Shown),
                    new ChatEntry("q1", At.AddMinutes(3), ChatFrom.Ai, ChatKind.Question, "Delete the copies?", ChatState.Open) { Choices = ["Yes", "No"] },
                    new ChatEntry("o1", At.AddMinutes(4), ChatFrom.Owner, ChatKind.Message, "Keep the newest", ChatState.Seen),
                    new ChatEntry("o2", At.AddMinutes(5), ChatFrom.Owner, ChatKind.Message, "Hello?", ChatState.Waiting),
                    new ChatEntry("o3", At.AddMinutes(6), ChatFrom.Owner, ChatKind.Answer, "No", ChatState.NotDelivered) { QuestionId = "q0" },
                ],
            },
            Activity =
            [
                Entry(At.AddMinutes(-10), "files", "read_file"),
                Entry(At.AddMinutes(1), "files", "read_file", """{"path":"C:\\Users\\Per\\Downloads\\notes.txt"}"""),
                Entry(At.AddMinutes(2), "chat", "tell_owner"),
                Entry(At.AddMinutes(1), "files", "read_file") with { DeviceId = "dev-bob" },
                Entry(At, "terminal", "run_command", """{"command":"Get-ChildItem"}"""),
            ],
        };
        using var chat = new ChatViewModel(engine);

        var items = chat.Items;
        Assert.Equal(
            [ChatItemKind.AiMessage, ChatItemKind.ToolCall, ChatItemKind.ToolCall, ChatItemKind.AiQuestion, ChatItemKind.OwnerMessage, ChatItemKind.OwnerMessage, ChatItemKind.OwnerAnswer],
            items.Select(item => item.Kind));

        Assert.Equal("AI on Anna's laptop · 14:02", items[0].Header);
        Assert.Equal("I'm going to tidy Downloads.", items[0].Text);
        Assert.Equal("", items[1].Header);
        Assert.StartsWith("Terminal", items[1].Text);
        Assert.Contains("Get-ChildItem", items[1].Text);
        Assert.StartsWith("Files · read a file", items[2].Text);
        Assert.Contains("notes.txt", items[2].Text);

        var question = items[3];
        Assert.Equal("AI on Anna's laptop · 14:05", question.Header);
        Assert.Equal(["Yes", "No"], question.Choices);
        Assert.Equal("q1", question.QuestionId);
        Assert.True(question.CanAnswer);

        Assert.Equal("You · 14:06 · Seen by the AI", items[4].Header);
        Assert.Equal("You · 14:07 · Waiting", items[5].Header);
        Assert.Equal("You · 14:08 · Not delivered", items[6].Header);
        Assert.Equal("No", items[6].Text);
    }

    [Fact]
    public void T_CHAT_33_no_chat_entries_means_no_tool_lines_and_questions_need_a_connected_device_with_chat()
    {
        var engine = new ChatEngine(Snapshot([Anna], chatDevices: []))
        {
            Activity = [Entry(At, "files", "read_file")],
        };
        using var chat = new ChatViewModel(engine);
        Assert.Empty(chat.Items);

        engine.Chat["dev-anna"] = [new ChatEntry("q1", At, ChatFrom.Ai, ChatKind.Question, "Ok?", ChatState.Open)];
        engine.RaiseChat(Anna, engine.Chat["dev-anna"][0]);
        Assert.False(Assert.Single(chat.Items, item => item.Kind == ChatItemKind.AiQuestion).CanAnswer);

        engine.Publish(Snapshot([Anna], chatDevices: ["dev-anna"]));
        Assert.True(Assert.Single(chat.Items, item => item.Kind == ChatItemKind.AiQuestion).CanAnswer);

        engine.Chat["dev-anna"] = [new ChatEntry("q1", At, ChatFrom.Ai, ChatKind.Question, "Ok?", ChatState.Closed)];
        engine.RaiseChat(Anna, engine.Chat["dev-anna"][0]);
        Assert.False(Assert.Single(chat.Items, item => item.Kind == ChatItemKind.AiQuestion).CanAnswer);
    }

    [Fact]
    public void T_CHAT_34_the_composer_says_why_it_is_disabled()
    {
        var engine = new ChatEngine(Snapshot([], chatDevices: []));
        using var chat = new ChatViewModel(engine);
        Assert.False(chat.CanSend);
        Assert.Equal("When an AI connects, you can write to it here.", chat.ComposerHint);

        // Paired but not connected: not listed, so the same hint.
        engine.Publish(Snapshot([], chatDevices: [], paired: [Anna]));
        chat.Draft = "Hello";
        Assert.False(chat.CanSend);
        Assert.Equal("When an AI connects, you can write to it here.", chat.ComposerHint);

        engine.Publish(Snapshot([Anna], chatDevices: []));
        Assert.False(chat.CanSend);
        Assert.Equal("Chat is off in Anna's laptop's Bridge, or that Bridge is older than 0.3.5.", chat.ComposerHint);

        engine.Publish(Snapshot([Anna], chatDevices: []) with { ChatNameTaken = true });
        Assert.Equal("Chat is off because a shared server is named \"chat\". Rename that server to use chat.", chat.ComposerHint);

        engine.Publish(Snapshot([Anna], chatDevices: ["dev-anna"]));
        Assert.True(chat.CanSend);
        Assert.Equal("", chat.ComposerHint);

        chat.Draft = "   ";
        Assert.False(chat.CanSend);
        Assert.Equal("", chat.ComposerHint);

        chat.Draft = new string('x', 2001);
        Assert.False(chat.CanSend);
        Assert.Equal("The message is longer than 2,000 characters. Shorten it.", chat.ComposerHint);

        chat.Draft = new string('x', 2000);
        Assert.True(chat.CanSend);
    }

    [Fact]
    public void T_CHAT_35_send_and_answer_go_to_the_engine_and_show_its_problem()
    {
        var engine = new ChatEngine(Snapshot([Anna], chatDevices: ["dev-anna"]));
        using var chat = new ChatViewModel(engine);

        chat.Draft = "Please stop.";
        chat.Send();
        Assert.Equal([("dev-anna", "Please stop.")], engine.Sent);
        Assert.Equal("", chat.Draft);
        Assert.Null(chat.Problem);

        engine.NextProblem = "Chat isn't on for this device.";
        chat.Draft = "Again";
        chat.Send();
        Assert.Equal("Again", chat.Draft);
        Assert.Equal("Chat isn't on for this device.", chat.Problem);

        engine.NextProblem = "That question is no longer open.";
        chat.Answer("q1", "Yes");
        Assert.Equal(("dev-anna", "q1", "Yes"), engine.Answers.Single());
        Assert.Equal("That question is no longer open.", chat.Problem);

        engine.NextProblem = null;
        chat.Answer("q2", "No");
        Assert.Null(chat.Problem);

        // Nothing is sent while the composer can't send.
        chat.Draft = " ";
        chat.Send();
        Assert.Equal(2, engine.Sent.Count);
    }

    [Fact]
    public void T_CHAT_36_new_ai_entries_count_as_unread_until_the_page_shows_that_device()
    {
        var engine = new ChatEngine(Snapshot([Anna, Bob], chatDevices: ["dev-anna", "dev-bob"]));
        using var chat = new ChatViewModel(engine);
        chat.IsVisible = false;

        engine.RaiseChat(Anna, new ChatEntry("a1", At, ChatFrom.Ai, ChatKind.Message, "One", ChatState.Shown));
        engine.RaiseChat(Anna, new ChatEntry("q1", At, ChatFrom.Ai, ChatKind.Question, "Two?", ChatState.Open));
        engine.RaiseChat(Anna, new ChatEntry("q1", At, ChatFrom.Ai, ChatKind.Question, "Two?", ChatState.Answered));
        engine.RaiseChat(Anna, new ChatEntry("o1", At, ChatFrom.Owner, ChatKind.Message, "Mine", ChatState.Waiting));
        engine.RaiseChat(Bob, new ChatEntry("b1", At, ChatFrom.Ai, ChatKind.Message, "Bob's AI", ChatState.Shown));

        Assert.Equal(2, chat.Devices.Single(device => device.DeviceId == "dev-anna").Unread);
        Assert.Equal(1, chat.Devices.Single(device => device.DeviceId == "dev-bob").Unread);
        Assert.Equal(3, chat.UnreadTotal);

        chat.IsVisible = true;
        Assert.Equal(0, chat.Devices.Single(device => device.DeviceId == "dev-anna").Unread);
        Assert.Equal(1, chat.UnreadTotal);

        engine.RaiseChat(Anna, new ChatEntry("a2", At, ChatFrom.Ai, ChatKind.Message, "Seen at once", ChatState.Shown));
        Assert.Equal(1, chat.UnreadTotal);

        chat.SelectedDeviceId = "dev-bob";
        Assert.Equal(0, chat.UnreadTotal);
    }

    [Fact]
    public void T_CHAT_37_changes_raise_property_changed_for_the_page()
    {
        var engine = new ChatEngine(Snapshot([Anna], chatDevices: ["dev-anna"]));
        using var chat = new ChatViewModel(engine);
        var changed = new List<string?>();
        chat.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        engine.Chat["dev-anna"] = [new ChatEntry("a1", At, ChatFrom.Ai, ChatKind.Message, "Hi", ChatState.Shown)];
        engine.RaiseChat(Anna, engine.Chat["dev-anna"][0]);
        Assert.Contains(nameof(ChatViewModel.Items), changed);
        Assert.Contains(nameof(ChatViewModel.UnreadTotal), changed);

        changed.Clear();
        chat.Draft = "x";
        Assert.Contains(nameof(ChatViewModel.Draft), changed);
        Assert.Contains(nameof(ChatViewModel.CanSend), changed);

        changed.Clear();
        engine.Publish(Snapshot([], chatDevices: []));
        Assert.Contains(nameof(ChatViewModel.Devices), changed);
        Assert.Contains(nameof(ChatViewModel.ComposerHint), changed);
    }

    [Fact]
    public void T_WAIT_30_the_page_says_while_the_selected_device_waits_for_a_reply()
    {
        // FS §3.8 "Waiting for the owner" (DEV-018); contract M3l-C1 §3.
        var engine = new ChatEngine(Snapshot([Anna, Bob], chatDevices: ["dev-anna", "dev-bob"]));
        using var chat = new ChatViewModel(engine);
        var changed = new List<string?>();
        chat.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
        Assert.Equal("dev-anna", chat.SelectedDeviceId);
        Assert.Null(chat.WaitingText);

        // Bob's AI waits: nothing shows while Anna is selected.
        var bobUntil = new DateTimeOffset(2026, 12, 8, 21, 5, 0, TimeSpan.FromHours(1));
        engine.Publish(Snapshot([Anna, Bob], chatDevices: ["dev-anna", "dev-bob"]) with { ChatWaits = [new ChatWait("dev-bob", bobUntil)] });
        Assert.Null(chat.WaitingText);
        Assert.DoesNotContain(nameof(ChatViewModel.WaitingText), changed);

        // Anna's AI waits too, until 14:30 local time.
        var annaUntil = new DateTimeOffset(2026, 12, 8, 14, 30, 0, TimeSpan.FromHours(1));
        engine.Publish(Snapshot([Anna, Bob], chatDevices: ["dev-anna", "dev-bob"]) with
        {
            ChatWaits = [new ChatWait("dev-anna", annaUntil), new ChatWait("dev-bob", bobUntil)],
        });
        Assert.Equal("The AI is waiting for your reply (until 14:30)", chat.WaitingText);
        Assert.Contains(nameof(ChatViewModel.WaitingText), changed);

        changed.Clear();
        chat.SelectedDeviceId = "dev-bob";
        Assert.Equal("The AI is waiting for your reply (until 21:05)", chat.WaitingText);
        Assert.Contains(nameof(ChatViewModel.WaitingText), changed);

        // Bob's wait ends.
        changed.Clear();
        engine.Publish(Snapshot([Anna, Bob], chatDevices: ["dev-anna", "dev-bob"]) with { ChatWaits = [new ChatWait("dev-anna", annaUntil)] });
        Assert.Null(chat.WaitingText);
        Assert.Contains(nameof(ChatViewModel.WaitingText), changed);

        // Bob disconnects: Anna is selected again and her wait shows.
        engine.Publish(Snapshot([Anna], chatDevices: ["dev-anna"]) with { ChatWaits = [new ChatWait("dev-anna", annaUntil)] });
        Assert.Equal("The AI is waiting for your reply (until 14:30)", chat.WaitingText);
    }

    private static ActivityEntry Entry(DateTimeOffset time, string server, string tool, string arguments = "{}") =>
        new(time, Anna.DeviceId, Anna.Name, server, tool, arguments, "allowed", "policy", "ok", 5);

    private static HostSnapshot Snapshot(IReadOnlyList<ConnectedDevice> sessions, IReadOnlyList<string> chatDevices,
        IReadOnlyList<ConnectedDevice>? paired = null) =>
        new(true, false, sessions, null, [], [], 0, false, []) { ChatDevices = chatDevices, PairedDevices = paired ?? sessions };

    private sealed class ChatEngine(HostSnapshot initial) : IHostEngine
    {
        public HostSnapshot Current { get; private set; } = initial;

        public event Action<HostSnapshot>? Changed;

        public event Action<ConnectedDevice, ChatEntry>? ChatChanged;

        public Dictionary<string, IReadOnlyList<ChatEntry>> Chat { get; } = new(StringComparer.Ordinal);

        public IReadOnlyList<ActivityEntry> Activity { get; init; } = [];

        public List<(string DeviceId, string Text)> Sent { get; } = [];

        public List<(string DeviceId, string QuestionId, string Text)> Answers { get; } = [];

        public string? NextProblem { get; set; }

        public void Publish(HostSnapshot snapshot)
        {
            Current = snapshot;
            Changed?.Invoke(snapshot);
        }

        public void RaiseChat(ConnectedDevice device, ChatEntry entry) => ChatChanged?.Invoke(device, entry);

        public IReadOnlyList<ChatEntry> ReadChat(string deviceId) => Chat.GetValueOrDefault(deviceId, []);

        public ChatSendResult SendChat(string deviceId, string text)
        {
            Sent.Add((deviceId, text));
            return NextProblem is null ? new ChatSendResult(true, null, "new-id") : new ChatSendResult(false, NextProblem);
        }

        public ChatSendResult AnswerChat(string deviceId, string questionId, string text)
        {
            Answers.Add((deviceId, questionId, text));
            return NextProblem is null ? new ChatSendResult(true, null, "new-id") : new ChatSendResult(false, NextProblem);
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
    }
}
