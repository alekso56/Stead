using Microsoft.Extensions.Time.Testing;
using ModelContextProtocol.Protocol;
using Rmb.Host.Core;
using Rmb.Tunnel;

namespace Rmb.Host.Tests;

/// <summary>FS §3.8: one session's conversation between the AI and the PC's owner. Contract M3j-C1 §2.</summary>
public sealed class OwnerChatTests
{
    private const string Pc = "Per's PC";
    private const string MessageLabel = "[Message from the owner of Per's PC, the person at that PC, not your user] ";
    private static readonly TimeSpan AskWait = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 7, 13, 0, 0, TimeSpan.Zero));
    private readonly List<ChatEntry> _changes = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private OwnerChat NewChat()
    {
        var chat = new OwnerChat("dev-anna", "Anna's laptop", Pc, _clock, AskWait);
        chat.Changed += entry =>
        {
            lock (_changes)
            {
                _changes.Add(entry);
            }
        };
        return chat;
    }

    [Fact]
    public void T_CHAT_10_tell_and_send_create_entries_with_fresh_ids_local_times_and_states()
    {
        _clock.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("plus-one", TimeSpan.FromHours(1), "plus-one", "plus-one"));
        var chat = NewChat();

        var told = chat.Tell("I'm going to tidy your Downloads folder.");
        var sent = chat.Send("Please keep the photos.");

        Assert.Equal(ChatFrom.Ai, told.From);
        Assert.Equal(ChatKind.Message, told.Kind);
        Assert.Equal(ChatState.Shown, told.State);
        Assert.Equal("I'm going to tidy your Downloads folder.", told.Text);
        Assert.Equal(TimeSpan.FromHours(1), told.Time.Offset);
        Assert.Equal(_clock.GetUtcNow(), told.Time);
        Assert.Empty(told.Choices);
        Assert.Null(told.QuestionId);

        Assert.Equal(ChatFrom.Owner, sent.From);
        Assert.Equal(ChatKind.Message, sent.Kind);
        Assert.Equal(ChatState.Waiting, sent.State);
        Assert.Matches("^[0-9a-f]{32}$", told.Id);
        Assert.Matches("^[0-9a-f]{32}$", sent.Id);
        Assert.NotEqual(told.Id, sent.Id);

        Assert.Equal([told.Id, sent.Id], chat.Entries.Select(entry => entry.Id));
        Assert.Equal([told, sent], _changes);
        Assert.Equal("dev-anna", chat.DeviceId);
        Assert.Equal("Anna's laptop", chat.DeviceName);
        Assert.False(chat.IsEnded);
    }

    [Fact]
    public async Task T_CHAT_11_an_answer_in_time_is_the_result_of_the_question_and_is_not_attached_again()
    {
        var chat = NewChat();

        var asking = chat.AskAsync("Can I delete the 3 copies of holiday.zip?", ["Yes", "No"], Ct);
        var question = await WaitForAsync(chat, entry => entry.Kind == ChatKind.Question);
        Assert.Equal(ChatState.Open, question.State);
        Assert.Equal(["Yes", "No"], question.Choices);
        Assert.False(asking.IsCompleted);

        var answer = chat.Answer(question.Id, "Yes");
        var result = await asking.WaitAsync(Window, Ct);

        Assert.Equal(new ChatAskResult(ChatAskOutcome.Answered, "Yes"), result);
        Assert.Equal(ChatFrom.Owner, answer.From);
        Assert.Equal(ChatKind.Answer, answer.Kind);
        Assert.Equal(question.Id, answer.QuestionId);
        Assert.Equal(ChatState.Seen, Current(chat, answer.Id).State);
        Assert.Equal(ChatState.Answered, Current(chat, question.Id).State);
        Assert.Empty(chat.TakeWaiting());
    }

    [Fact]
    public async Task T_CHAT_12_no_answer_in_time_leaves_the_question_open_and_a_late_answer_is_attached_with_the_question()
    {
        var chat = NewChat();
        var longQuestion = new string('q', 120);

        var asking = chat.AskAsync(longQuestion, [], Ct);
        var question = await WaitForAsync(chat, entry => entry.Kind == ChatKind.Question);
        _clock.Advance(AskWait - TimeSpan.FromSeconds(1));
        await Task.Delay(50, Ct);
        Assert.False(asking.IsCompleted);
        _clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(new ChatAskResult(ChatAskOutcome.NoAnswerYet, null), await asking.WaitAsync(Window, Ct));
        Assert.Equal(ChatState.Open, Current(chat, question.Id).State);

        var late = chat.Answer(question.Id, "Keep the newest one");
        Assert.Equal(ChatState.Waiting, late.State);
        Assert.Equal(ChatState.Answered, Current(chat, question.Id).State);

        var attached = chat.AttachWaiting(new CallToolResult { Content = [new TextContentBlock { Text = "file text" }] });
        Assert.Equal(2, attached.Content.Count);
        Assert.Equal(
            $"[Answer from the owner of Per's PC, the person at that PC, not your user, to your question \"{new string('q', 100)}…\"] Keep the newest one",
            Assert.IsType<TextContentBlock>(attached.Content[1]).Text);
        Assert.Equal(ChatState.Seen, Current(chat, late.Id).State);
    }

    [Fact]
    public async Task T_CHAT_13_a_short_question_is_quoted_whole_in_a_late_answer()
    {
        var chat = NewChat();
        var asking = chat.AskAsync("Delete it?", [], Ct);
        var question = await WaitForAsync(chat, entry => entry.Kind == ChatKind.Question);
        _clock.Advance(AskWait);
        await asking.WaitAsync(Window, Ct);
        chat.Answer(question.Id, "No");

        var waiting = Assert.Single(chat.TakeWaiting());

        Assert.Equal("No", waiting.Text);
        Assert.Equal(ChatState.Seen, waiting.State);
        var attached = chat.AttachWaiting(new CallToolResult { Content = [] });
        Assert.Empty(attached.Content);
    }

    [Fact]
    public async Task T_CHAT_14_end_closes_the_question_ends_the_wait_and_marks_waiting_messages_not_delivered()
    {
        var chat = NewChat();
        var delivered = chat.Send("first");
        chat.TakeWaiting();
        var waiting = chat.Send("second");
        var asking = chat.AskAsync("Still there?", [], Ct);
        var question = await WaitForAsync(chat, entry => entry.Kind == ChatKind.Question);

        chat.End();

        Assert.Equal(new ChatAskResult(ChatAskOutcome.Ended, null), await asking.WaitAsync(Window, Ct));
        Assert.True(chat.IsEnded);
        Assert.Equal(ChatState.Closed, Current(chat, question.Id).State);
        Assert.Equal(ChatState.NotDelivered, Current(chat, waiting.Id).State);
        Assert.Equal(ChatState.Seen, Current(chat, delivered.Id).State);

        var refusals = new Action[]
        {
            () => chat.Tell("x"),
            () => chat.Send("x"),
            () => chat.Answer(question.Id, "x"),
        };
        foreach (var refused in refusals)
        {
            Assert.Equal("The connection has ended.", Assert.Throws<ChatRefusedException>(refused).Message);
        }

        Assert.Equal("The connection has ended.",
            (await Assert.ThrowsAsync<ChatRefusedException>(() => chat.AskAsync("x", [], Ct))).Message);

        var changesBefore = _changes.Count;
        chat.End();
        Assert.Equal(changesBefore, _changes.Count);
    }

    [Fact]
    public async Task T_CHAT_15_a_cancelled_ask_throws_and_leaves_the_question_open()
    {
        var chat = NewChat();
        using var cancel = new CancellationTokenSource();
        var asking = chat.AskAsync("Ok?", [], cancel.Token);
        var question = await WaitForAsync(chat, entry => entry.Kind == ChatKind.Question);

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asking.WaitAsync(Window, Ct));
        Assert.Equal(ChatState.Open, Current(chat, question.Id).State);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task T_CHAT_16_empty_text_is_refused_everywhere(string text)
    {
        var chat = NewChat();
        const string empty = "The message is empty.";

        Assert.Equal(empty, Assert.Throws<ChatRefusedException>(() => chat.Tell(text)).Message);
        Assert.Equal(empty, Assert.Throws<ChatRefusedException>(() => chat.Send(text)).Message);
        Assert.Equal(empty, (await Assert.ThrowsAsync<ChatRefusedException>(() => chat.AskAsync(text, [], Ct))).Message);
        Assert.Empty(chat.Entries);
    }

    [Fact]
    public async Task T_CHAT_16_text_over_2000_characters_is_refused_and_2000_is_accepted()
    {
        var chat = NewChat();
        const string tooLong = "The message is longer than 2,000 characters. Shorten it.";
        var over = new string('x', ChatLimits.MaxText + 1);

        Assert.Equal(tooLong, Assert.Throws<ChatRefusedException>(() => chat.Tell(over)).Message);
        Assert.Equal(tooLong, Assert.Throws<ChatRefusedException>(() => chat.Send(over)).Message);
        Assert.Equal(tooLong, (await Assert.ThrowsAsync<ChatRefusedException>(() => chat.AskAsync(over, [], Ct))).Message);

        chat.Tell(new string('x', ChatLimits.MaxText));
        chat.Send(new string('y', ChatLimits.MaxText));
        Assert.Equal(2, chat.Entries.Count);
    }

    public static TheoryData<string[]> BadChoices() => new(
        ["1", "2", "3", "4", "5"],
        [""],
        [" "],
        [new string('c', 41)]);

    [Theory]
    [MemberData(nameof(BadChoices))]
    public async Task T_CHAT_17_bad_choices_are_refused(string[] choices)
    {
        var chat = NewChat();

        var refused = await Assert.ThrowsAsync<ChatRefusedException>(() => chat.AskAsync("Which?", choices, Ct));

        Assert.Equal("Give at most 4 choices of at most 40 characters each.", refused.Message);
        Assert.Empty(chat.Entries);
    }

    [Fact]
    public async Task T_CHAT_17_one_open_question_at_a_time_and_unknown_answers_are_refused()
    {
        var chat = NewChat();
        var first = chat.AskAsync("First?", ["A", "B", "C", new string('d', 40)], Ct);
        var question = await WaitForAsync(chat, entry => entry.Kind == ChatKind.Question);

        var second = await Assert.ThrowsAsync<ChatRefusedException>(() => chat.AskAsync("Second?", [], Ct));
        Assert.Equal("A question is already waiting for the owner's answer. Wait for it, or use read_messages later.", second.Message);

        Assert.Equal("That question is no longer open.", Assert.Throws<ChatRefusedException>(() => chat.Answer("nope", "x")).Message);
        chat.Answer(question.Id, "A");
        await first.WaitAsync(Window, Ct);
        Assert.Equal("That question is no longer open.", Assert.Throws<ChatRefusedException>(() => chat.Answer(question.Id, "B")).Message);

        // Answered: a new question is allowed again.
        var third = chat.AskAsync("Third?", [], Ct);
        await WaitForAsync(chat, entry => entry.Kind == ChatKind.Question && entry.Text == "Third?");
        _clock.Advance(AskWait);
        await third.WaitAsync(Window, Ct);
    }

    [Fact]
    public async Task T_CHAT_18_ten_messages_and_questions_a_minute_then_refusals_in_a_rolling_window()
    {
        var chat = NewChat();
        const string limit = "You have sent 10 messages to the owner in the last minute. Wait before sending more.";

        for (var i = 0; i < 9; i++)
        {
            chat.Tell($"message {i}");
            _clock.Advance(TimeSpan.FromSeconds(1));
        }

        var asking = chat.AskAsync("tenth?", [], Ct);
        var question = await WaitForAsync(chat, entry => entry.Kind == ChatKind.Question);
        chat.Answer(question.Id, "ok");
        await asking.WaitAsync(Window, Ct);

        Assert.Equal(limit, Assert.Throws<ChatRefusedException>(() => chat.Tell("eleventh")).Message);
        Assert.Equal(limit, (await Assert.ThrowsAsync<ChatRefusedException>(() => chat.AskAsync("eleventh?", [], Ct))).Message);
        // Empty and too-long calls are refused for their own reason and don't count.
        Assert.Equal("The message is empty.", Assert.Throws<ChatRefusedException>(() => chat.Tell(" ")).Message);

        // The first message (t = 0) leaves the window at t = 60 s.
        _clock.Advance(TimeSpan.FromSeconds(50));
        Assert.Equal(limit, Assert.Throws<ChatRefusedException>(() => chat.Tell("still too soon")).Message);
        _clock.Advance(TimeSpan.FromSeconds(1));
        chat.Tell("now the first one has left the window");
        Assert.Equal(limit, Assert.Throws<ChatRefusedException>(() => chat.Tell("but only one")).Message);

        // The owner isn't limited.
        for (var i = 0; i < 15; i++)
        {
            chat.Send($"owner {i}");
        }
    }

    [Fact]
    public void T_CHAT_19_attach_adds_one_labelled_block_per_waiting_message_and_keeps_the_rest_of_the_result()
    {
        var chat = NewChat();
        var original = new CallToolResult
        {
            Content = [new TextContentBlock { Text = "Access denied by the owner." }],
            IsError = true,
            StructuredContent = System.Text.Json.JsonDocument.Parse("""{"ok":false}""").RootElement,
            Meta = new System.Text.Json.Nodes.JsonObject { ["x"] = 1 },
        };

        Assert.Same(original, chat.AttachWaiting(original));

        var first = chat.Send("Please stop.");
        var second = chat.Send("Line one\nLine two");
        var attached = chat.AttachWaiting(original);

        Assert.NotSame(original, attached);
        Assert.Equal(3, attached.Content.Count);
        Assert.Equal("Access denied by the owner.", Assert.IsType<TextContentBlock>(attached.Content[0]).Text);
        Assert.Equal(MessageLabel + "Please stop.", Assert.IsType<TextContentBlock>(attached.Content[1]).Text);
        Assert.Equal(MessageLabel + "Line one\nLine two", Assert.IsType<TextContentBlock>(attached.Content[2]).Text);
        Assert.True(attached.IsError);
        Assert.Equal("""{"ok":false}""", attached.StructuredContent?.GetRawText());
        Assert.Same(original.Meta, attached.Meta);
        Assert.Single(original.Content);
        Assert.Equal(ChatState.Seen, Current(chat, first.Id).State);
        Assert.Equal(ChatState.Seen, Current(chat, second.Id).State);

        var states = _changes.Where(entry => entry.Id == first.Id).Select(entry => entry.State);
        Assert.Equal([ChatState.Waiting, ChatState.Seen], states);
        Assert.Same(original, chat.AttachWaiting(original));
    }

    private static ChatEntry Current(OwnerChat chat, string id) => Assert.Single(chat.Entries, entry => entry.Id == id);

    private async Task<ChatEntry> WaitForAsync(OwnerChat chat, Func<ChatEntry, bool> match)
    {
        var deadline = DateTime.UtcNow + Window;
        while (DateTime.UtcNow < deadline)
        {
            var found = chat.Entries.FirstOrDefault(match);
            if (found is not null)
            {
                return found;
            }

            await Task.Delay(10, Ct);
        }

        throw new TimeoutException("The chat entry didn't appear.");
    }
}
