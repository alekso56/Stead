using Microsoft.Extensions.Time.Testing;
using Rmb.Host.Core;
using Rmb.Tunnel;

namespace Rmb.Host.Tests;

/// <summary>FS §3.8 "Waiting for the owner" (DEV-018, R20): OwnerChat.WaitAsync. Contract M3l-C1 §1.</summary>
public sealed class ChatWaitTests
{
    private const string WaitRange = "wait_minutes must be a whole number from 1 to 1440.";
    private const string AlreadyWaiting = "You are already waiting for the owner on this PC.";
    private static readonly TimeSpan AskWait = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 8, 13, 0, 0, TimeSpan.Zero));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private OwnerChat NewChat() => new("dev-anna", "Anna's laptop", "Per's PC", _clock, AskWait);

    [Fact]
    public async Task T_WAIT_01_messages_already_waiting_come_back_at_once_and_are_seen()
    {
        var chat = NewChat();
        var changes = 0;
        chat.WaitChanged += () => changes++;
        var first = chat.Send("Are you still there?");
        var second = chat.Send("Please use the D: drive.");

        var waiting = chat.WaitAsync(TimeSpan.FromMinutes(10), null, Ct);

        Assert.True(waiting.IsCompleted, "a wait with messages already waiting didn't return at once");
        var result = await waiting;
        Assert.Equal(ChatWaitOutcome.Messages, result.Outcome);
        Assert.Equal([first.Id, second.Id], result.Messages.Select(entry => entry.Id));
        Assert.All(result.Messages, entry => Assert.Equal(ChatState.Seen, entry.State));
        Assert.All(chat.Entries, entry => Assert.Equal(ChatState.Seen, entry.State));
        Assert.Null(chat.WaitingUntil);
        Assert.Equal(0, changes);
    }

    [Fact]
    public async Task T_WAIT_02_an_owner_message_during_the_wait_ends_it_with_that_message()
    {
        _clock.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("plus-one", TimeSpan.FromHours(1), "plus-one", "plus-one"));
        var chat = NewChat();
        var changes = 0;
        chat.WaitChanged += () => changes++;

        var waiting = chat.WaitAsync(TimeSpan.FromMinutes(30), null, Ct);

        Assert.False(waiting.IsCompleted);
        Assert.Equal(_clock.GetLocalNow() + TimeSpan.FromMinutes(30), chat.WaitingUntil);
        Assert.Equal(TimeSpan.FromHours(1), chat.WaitingUntil!.Value.Offset);
        Assert.Equal(1, changes);

        _clock.Advance(TimeSpan.FromMinutes(5));
        Assert.False(waiting.IsCompleted);
        var sent = chat.Send("Come back to the photos folder.");

        var result = await waiting.WaitAsync(Window, Ct);
        Assert.Equal(ChatWaitOutcome.Messages, result.Outcome);
        var message = Assert.Single(result.Messages);
        Assert.Equal((sent.Id, "Come back to the photos folder.", ChatState.Seen), (message.Id, message.Text, message.State));
        Assert.Equal(ChatState.Seen, chat.Entries.Single(entry => entry.Id == sent.Id).State);
        Assert.Null(chat.WaitingUntil);
        Assert.Equal(2, changes);
    }

    [Fact]
    public async Task T_WAIT_03_at_the_time_limit_it_returns_no_messages()
    {
        var chat = NewChat();
        var waiting = chat.WaitAsync(TimeSpan.FromMinutes(1), null, Ct);

        _clock.Advance(TimeSpan.FromSeconds(59));
        Assert.False(waiting.IsCompleted, "the wait ended before its time");
        _clock.Advance(TimeSpan.FromSeconds(1));

        var result = await waiting.WaitAsync(Window, Ct);
        Assert.Equal(ChatWaitOutcome.NoMessages, result.Outcome);
        Assert.Empty(result.Messages);
        Assert.Null(chat.WaitingUntil);
    }

    [Fact]
    public async Task T_WAIT_04_a_late_answer_to_an_earlier_question_ends_the_wait()
    {
        var chat = NewChat();
        var asking = chat.AskAsync("Can I delete the copies?", ["Yes", "No"], Ct);
        _clock.Advance(AskWait);
        Assert.Equal(ChatAskOutcome.NoAnswerYet, (await asking.WaitAsync(Window, Ct)).Outcome);
        var question = chat.Entries.Single(entry => entry.Kind == ChatKind.Question);

        var waiting = chat.WaitAsync(TimeSpan.FromMinutes(10), null, Ct);
        Assert.False(waiting.IsCompleted);
        var answer = chat.Answer(question.Id, "Yes");

        var result = await waiting.WaitAsync(Window, Ct);
        Assert.Equal(ChatWaitOutcome.Messages, result.Outcome);
        var delivered = Assert.Single(result.Messages);
        Assert.Equal((answer.Id, ChatKind.Answer, "Yes", question.Id, ChatState.Seen),
            (delivered.Id, delivered.Kind, delivered.Text, delivered.QuestionId, delivered.State));
    }

    [Fact]
    public async Task T_WAIT_05_an_answer_in_time_goes_to_the_question_and_the_wait_goes_on()
    {
        var chat = NewChat();
        var waiting = chat.WaitAsync(TimeSpan.FromMinutes(10), null, Ct);
        var asking = chat.AskAsync("Which folder?", [], Ct);
        var question = chat.Entries.Single(entry => entry.Kind == ChatKind.Question);

        chat.Answer(question.Id, "Documents");

        var asked = await asking.WaitAsync(Window, Ct);
        Assert.Equal((ChatAskOutcome.Answered, "Documents"), (asked.Outcome, asked.Answer));
        await Task.Yield();
        Assert.False(waiting.IsCompleted, "an answer the question already returned also ended the wait");

        var sent = chat.Send("And then stop.");
        var result = await waiting.WaitAsync(Window, Ct);
        Assert.Equal([sent.Id], result.Messages.Select(entry => entry.Id));
    }

    [Fact]
    public async Task T_WAIT_06_the_end_of_the_session_ends_the_wait()
    {
        var chat = NewChat();
        var waiting = chat.WaitAsync(TimeSpan.FromHours(24), null, Ct);
        Assert.NotNull(chat.WaitingUntil);

        chat.End();

        var result = await waiting.WaitAsync(Window, Ct);
        Assert.Equal(ChatWaitOutcome.Ended, result.Outcome);
        Assert.Empty(result.Messages);
        Assert.Null(chat.WaitingUntil);
    }

    [Fact]
    public async Task T_WAIT_07_a_cancelled_wait_throws_and_leaves_later_messages_waiting()
    {
        var chat = NewChat();
        using var cancel = new CancellationTokenSource();
        var waiting = chat.WaitAsync(TimeSpan.FromMinutes(10), null, cancel.Token);

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(Window, Ct));
        Assert.Null(chat.WaitingUntil);
        var later = chat.Send("Are you there?");
        Assert.Equal(ChatState.Waiting, chat.Entries.Single(entry => entry.Id == later.Id).State);

        // The next wait returns it at once.
        var next = await chat.WaitAsync(TimeSpan.FromMinutes(1), null, Ct).WaitAsync(Window, Ct);
        Assert.Equal([later.Id], next.Messages.Select(entry => entry.Id));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(59)]
    [InlineData(90)]
    [InlineData(1441 * 60)]
    [InlineData(-60)]
    public async Task T_WAIT_08_a_wait_outside_1_to_1440_whole_minutes_is_refused(int seconds)
    {
        var chat = NewChat();

        var refusal = await Assert.ThrowsAsync<ChatRefusedException>(() => chat.WaitAsync(TimeSpan.FromSeconds(seconds), null, Ct));

        Assert.Equal(WaitRange, refusal.Message);
        Assert.Null(chat.WaitingUntil);
    }

    [Fact]
    public async Task T_WAIT_08_one_and_1440_minutes_are_accepted_one_wait_at_a_time_and_none_after_the_end()
    {
        var chat = NewChat();
        var shortest = chat.WaitAsync(TimeSpan.FromMinutes(1), null, Ct);
        Assert.False(shortest.IsCompleted);

        var second = await Assert.ThrowsAsync<ChatRefusedException>(() => chat.WaitAsync(TimeSpan.FromMinutes(5), null, Ct));
        Assert.Equal(AlreadyWaiting, second.Message);
        Assert.False(shortest.IsCompleted, "the refused second wait ended the first");

        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(ChatWaitOutcome.NoMessages, (await shortest.WaitAsync(Window, Ct)).Outcome);

        // After the first wait ended, a new one is allowed.
        var longest = chat.WaitAsync(TimeSpan.FromMinutes(1440), null, Ct);
        Assert.False(longest.IsCompleted);
        Assert.Equal(_clock.GetLocalNow() + TimeSpan.FromMinutes(1440), chat.WaitingUntil);

        chat.End();
        await longest.WaitAsync(Window, Ct);
        var ended = await Assert.ThrowsAsync<ChatRefusedException>(() => chat.WaitAsync(TimeSpan.FromSeconds(1), null, Ct));
        Assert.Equal("The connection has ended.", ended.Message);
    }

    [Fact]
    public async Task T_WAIT_09_progress_is_reported_every_30_seconds_until_the_limit()
    {
        var chat = NewChat();
        var reports = new List<TimeSpan>();
        var waiting = chat.WaitAsync(TimeSpan.FromMinutes(2), new SynchronousProgress(value => { lock (reports) { reports.Add(value); } }), Ct);

        _clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal([TimeSpan.FromSeconds(30)], Reports());
        _clock.Advance(TimeSpan.FromSeconds(30));
        _clock.Advance(TimeSpan.FromSeconds(29));
        Assert.Equal([TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60)], Reports());
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal([TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(90)], Reports());

        _clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(ChatWaitOutcome.NoMessages, (await waiting.WaitAsync(Window, Ct)).Outcome);
        _clock.Advance(TimeSpan.FromMinutes(5));

        // None at the limit itself, and none after the wait ended.
        Assert.Equal([TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(90)], Reports());

        TimeSpan[] Reports()
        {
            lock (reports)
            {
                return [.. reports];
            }
        }
    }

    private sealed class SynchronousProgress(Action<TimeSpan> report) : IProgress<TimeSpan>
    {
        public void Report(TimeSpan value) => report(value);
    }
}
