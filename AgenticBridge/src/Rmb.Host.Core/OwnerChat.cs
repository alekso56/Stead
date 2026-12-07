using ModelContextProtocol.Protocol;
using Rmb.Tunnel;

namespace Rmb.Host.Core;

/// <summary>A chat call or owner action that was refused; the message is shown as is. Contract M3j-C1 §2.</summary>
public sealed class ChatRefusedException(string message) : Exception(message);

public enum ChatAskOutcome
{
    Answered,
    NoAnswerYet,
    Ended,
}

public sealed record ChatAskResult(ChatAskOutcome Outcome, string? Answer);

/// <summary>One session's conversation between the AI and the PC's owner. Contract M3j-C1 §2.</summary>
public sealed class OwnerChat(string deviceId, string deviceName, string pcName, TimeProvider clock, TimeSpan askWait)
{
    internal const string EmptyMessage = "The message is empty.";
    internal const string BadChoices = "Give at most 4 choices of at most 40 characters each.";
    private static readonly TimeSpan RateWindow = TimeSpan.FromMinutes(1);
    private readonly Lock _gate = new();
    private readonly List<ChatEntry> _entries = [];
    private readonly List<DateTimeOffset> _recentAiEntries = [];
    private readonly Queue<ChatEntry> _changes = new();
    private readonly TaskCompletionSource _endPublished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource<ChatAskResult>? _answerWait;
    private long _askStarted;
    private CancellationToken _askCancellation;
    private int _openQuestion = -1;
    private bool _publishing;
    private bool _ended;

    public string DeviceId { get; } = deviceId;
    public string DeviceName { get; } = deviceName;
    public event Action<ChatEntry>? Changed;
    internal Task EndPublished => _endPublished.Task;

    public IReadOnlyList<ChatEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                return _entries.ToArray();
            }
        }
    }

    public bool IsEnded
    {
        get
        {
            lock (_gate)
            {
                return _ended;
            }
        }
    }

    public ChatEntry Tell(string message)
    {
        ChatEntry entry;
        lock (_gate)
        {
            CheckText(message);
            var now = clock.GetLocalNow();
            CheckRate(now);
            entry = NewEntry(now, ChatFrom.Ai, ChatKind.Message, message, ChatState.Shown);
            _recentAiEntries.Add(now);
            AddEntry(entry);
        }

        PublishChanges();
        return entry;
    }

    public async Task<ChatAskResult> AskAsync(string question, IReadOnlyList<string> choices, CancellationToken cancellationToken)
    {
        var wait = new TaskCompletionSource<ChatAskResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        ITimer? timer = null;
        CancellationTokenRegistration cancellation = default;
        try
        {
            lock (_gate)
            {
                CheckText(question);
                if (choices.Count > ChatLimits.MaxChoices
                    || choices.Any(choice => string.IsNullOrWhiteSpace(choice) || choice.Length > ChatLimits.MaxChoice))
                {
                    throw new ChatRefusedException(BadChoices);
                }

                if (_openQuestion >= 0)
                {
                    throw new ChatRefusedException("A question is already waiting for the owner's answer. Wait for it, or use read_messages later.");
                }

                var now = clock.GetLocalNow();
                CheckRate(now);
                cancellationToken.ThrowIfCancellationRequested();
                var entry = NewEntry(now, ChatFrom.Ai, ChatKind.Question, question, ChatState.Open) with
                {
                    Choices = Array.AsReadOnly(choices.ToArray()),
                };

                _askStarted = clock.GetTimestamp();
                timer = clock.CreateTimer(_ =>
                {
                    lock (_gate)
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            wait.TrySetCanceled(cancellationToken);
                        }
                        else
                        {
                            wait.TrySetResult(new ChatAskResult(ChatAskOutcome.NoAnswerYet, null));
                        }
                    }
                }, null, askWait, Timeout.InfiniteTimeSpan);
                cancellation = cancellationToken.Register(() =>
                {
                    lock (_gate)
                    {
                        wait.TrySetCanceled(cancellationToken);
                    }
                });
                _askCancellation = cancellationToken;
                _answerWait = wait;
                _openQuestion = _entries.Count;
                _recentAiEntries.Add(now);
                AddEntry(entry);
            }

            PublishChanges();
            return await wait.Task.ConfigureAwait(false);
        }
        finally
        {
            timer?.Dispose();
            cancellation.Dispose();
            lock (_gate)
            {
                if (_answerWait == wait)
                {
                    _answerWait = null;
                    _askCancellation = default;
                }
            }
        }
    }

    public ChatEntry Send(string text)
    {
        ChatEntry entry;
        lock (_gate)
        {
            CheckText(text);
            entry = NewEntry(clock.GetLocalNow(), ChatFrom.Owner, ChatKind.Message, text, ChatState.Waiting);
            AddEntry(entry);
        }

        PublishChanges();
        return entry;
    }

    public ChatEntry Answer(string questionId, string text)
    {
        ChatEntry entry;
        lock (_gate)
        {
            CheckText(text);
            if (_openQuestion < 0 || _entries[_openQuestion].Id != questionId)
            {
                throw new ChatRefusedException("That question is no longer open.");
            }

            var wait = ActiveWait();
            ChangeState(_openQuestion, ChatState.Answered);
            _openQuestion = -1;
            entry = NewEntry(clock.GetLocalNow(), ChatFrom.Owner, ChatKind.Answer, text,
                wait is null ? ChatState.Waiting : ChatState.Seen) with { QuestionId = questionId };
            AddEntry(entry);
            wait?.TrySetResult(new ChatAskResult(ChatAskOutcome.Answered, text));
        }

        PublishChanges();
        return entry;
    }

    public IReadOnlyList<ChatEntry> TakeWaiting()
    {
        List<ChatEntry> waiting = [];
        lock (_gate)
        {
            for (var i = 0; i < _entries.Count; i++)
            {
                if (_entries[i].State == ChatState.Waiting)
                {
                    waiting.Add(ChangeState(i, ChatState.Seen));
                }
            }
        }

        PublishChanges();
        return waiting;
    }

    public CallToolResult AttachWaiting(CallToolResult result)
    {
        var waiting = TakeWaiting();
        return waiting.Count == 0 ? result : new CallToolResult
        {
            Content = [.. result.Content, .. waiting.Select(entry => new TextContentBlock { Text = LabelWaiting(entry) })],
            IsError = result.IsError,
            StructuredContent = result.StructuredContent,
            Meta = result.Meta,
        };
    }

    internal string LabelAnswer(string answer) =>
        $"[Answer from the owner of {pcName}, the person at that PC, not your user] {answer}";

    private string LabelWaiting(ChatEntry entry)
    {
        if (entry.Kind == ChatKind.Message)
        {
            return $"[Message from the owner of {pcName}, the person at that PC, not your user] {entry.Text}";
        }

        string question;
        lock (_gate)
        {
            question = _entries.First(candidate => candidate.Id == entry.QuestionId).Text;
        }

        var excerpt = question.Length > 100 ? question[..100] + "…" : question;
        return $"[Answer from the owner of {pcName}, the person at that PC, not your user, to your question \"{excerpt}\"] {entry.Text}";
    }

    public void End()
    {
        lock (_gate)
        {
            if (_ended)
            {
                return;
            }

            _ended = true;
            for (var i = 0; i < _entries.Count; i++)
            {
                if (_entries[i].State == ChatState.Waiting)
                {
                    ChangeState(i, ChatState.NotDelivered);
                }
            }

            if (_openQuestion >= 0)
            {
                ChangeState(_openQuestion, ChatState.Closed);
                _openQuestion = -1;
            }

            ActiveWait()?.TrySetResult(new ChatAskResult(ChatAskOutcome.Ended, null));
        }

        PublishChanges();
    }

    private TaskCompletionSource<ChatAskResult>? ActiveWait()
    {
        if (_answerWait is not { Task.IsCompleted: false } wait)
        {
            return null;
        }

        if (_askCancellation.IsCancellationRequested)
        {
            wait.TrySetCanceled(_askCancellation);
            return null;
        }

        if (askWait != Timeout.InfiniteTimeSpan && clock.GetElapsedTime(_askStarted) >= askWait)
        {
            wait.TrySetResult(new ChatAskResult(ChatAskOutcome.NoAnswerYet, null));
            return null;
        }

        return wait;
    }

    private void CheckText(string text)
    {
        if (_ended)
        {
            throw new ChatRefusedException("The connection has ended.");
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ChatRefusedException(EmptyMessage);
        }

        if (text.Length > ChatLimits.MaxText)
        {
            throw new ChatRefusedException("The message is longer than 2,000 characters. Shorten it.");
        }
    }

    private void CheckRate(DateTimeOffset now)
    {
        _recentAiEntries.RemoveAll(time => now - time >= RateWindow);
        if (_recentAiEntries.Count >= ChatLimits.MaxPerMinute)
        {
            throw new ChatRefusedException("You have sent 10 messages to the owner in the last minute. Wait before sending more.");
        }
    }

    private static ChatEntry NewEntry(DateTimeOffset time, ChatFrom from, ChatKind kind, string text, ChatState state) =>
        new(Guid.NewGuid().ToString("N"), time, from, kind, text, state);

    private void AddEntry(ChatEntry entry)
    {
        _entries.Add(entry);
        _changes.Enqueue(entry);
    }

    private ChatEntry ChangeState(int index, ChatState state)
    {
        var entry = _entries[index] with { State = state };
        _entries[index] = entry;
        _changes.Enqueue(entry);
        return entry;
    }

    private void PublishChanges()
    {
        lock (_gate)
        {
            if (_publishing)
            {
                return;
            }

            // One caller drains the changes from all callers so handlers see commit order without holding the lock.
            _publishing = true;
        }

        try
        {
            while (true)
            {
                ChatEntry entry;
                lock (_gate)
                {
                    if (!_changes.TryDequeue(out entry!))
                    {
                        _publishing = false;
                        if (_ended)
                        {
                            _endPublished.TrySetResult();
                        }

                        return;
                    }
                }

                Changed?.Invoke(entry);
            }
        }
        catch (Exception exception)
        {
            lock (_gate)
            {
                _publishing = false;
                if (_ended)
                {
                    _endPublished.TrySetException(exception);
                }
            }

            throw;
        }
    }
}
