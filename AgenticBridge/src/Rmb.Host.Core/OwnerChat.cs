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

/// <summary>How a wait for the owner ended. Contract M3l-C1 §1.</summary>
public enum ChatWaitOutcome
{
    Messages,
    NoMessages,
    Ended,
}

/// <summary>The result of a wait for the owner: the owner messages it delivered, now seen. Contract M3l-C1 §1.</summary>
public sealed record ChatWaitResult(ChatWaitOutcome Outcome, IReadOnlyList<ChatEntry> Messages);

/// <summary>One session's conversation between the AI and the PC's owner. Contract M3j-C1 §2.</summary>
public sealed class OwnerChat(string deviceId, string deviceName, string pcName, TimeProvider clock, TimeSpan askWait)
{
    internal const string EmptyMessage = "The message is empty.";
    internal const string BadChoices = "Give at most 4 choices of at most 40 characters each.";
    internal const int MaxWaitMinutes = 1440;
    internal const string BadWaitMinutes = "wait_minutes must be a whole number from 1 to 1440.";
    private const string ConnectionEnded = "The connection has ended.";
    private static readonly TimeSpan RateWindow = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromSeconds(30);
    private readonly Lock _gate = new();
    private readonly List<ChatEntry> _entries = [];
    private readonly List<DateTimeOffset> _recentAiEntries = [];
    private readonly Queue<ChatEntry> _changes = new();
    private readonly TaskCompletionSource _endPublished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource<ChatAskResult>? _answerWait;
    private OwnerWait? _ownerWait;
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

    /// <summary>When the open wait for the owner ends, in local time; null when the AI isn't waiting. Contract M3l-C1 §1.</summary>
    public DateTimeOffset? WaitingUntil
    {
        get
        {
            lock (_gate)
            {
                return _ownerWait?.Until;
            }
        }
    }

    /// <summary>Raised after <see cref="WaitingUntil"/> changes, outside the lock. Contract M3l-C1 §1.</summary>
    public event Action? WaitChanged;

    /// <summary>Waits for owner messages; see contract M3l-C1 §1.</summary>
    public async Task<ChatWaitResult> WaitAsync(TimeSpan wait, IProgress<TimeSpan>? progress, CancellationToken cancellationToken)
    {
        OwnerWait? opened = null;
        ITimer? deadline = null;
        ITimer? progressTimer = null;
        CancellationTokenRegistration cancellation = default;
        var tookWaiting = false;
        try
        {
            lock (_gate)
            {
                if (_ended)
                {
                    throw new ChatRefusedException(ConnectionEnded);
                }

                if (wait.Ticks < TimeSpan.TicksPerMinute || wait.Ticks > MaxWaitMinutes * TimeSpan.TicksPerMinute
                    || wait.Ticks % TimeSpan.TicksPerMinute != 0)
                {
                    throw new ChatRefusedException(BadWaitMinutes);
                }

                if (_ownerWait is not null)
                {
                    throw new ChatRefusedException("You are already waiting for the owner on this PC.");
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (TakeWaitingUnderLock() is { Count: > 0 } waiting)
                {
                    tookWaiting = true;
                    return new ChatWaitResult(ChatWaitOutcome.Messages, waiting);
                }

                var pending = new OwnerWait(clock.GetLocalNow() + wait, cancellationToken);
                var started = clock.GetTimestamp();
                deadline = clock.CreateTimer(_ => ExpireWait(pending), null, wait, Timeout.InfiniteTimeSpan);
                if (progress is not null)
                {
                    var elapsed = TimeSpan.Zero;
                    progressTimer = clock.CreateTimer(_ =>
                    {
                        TimeSpan report;
                        lock (_gate)
                        {
                            elapsed += ProgressInterval;
                            if (elapsed >= wait || clock.GetElapsedTime(started) >= wait || pending.Result is not null
                                || cancellationToken.IsCancellationRequested)
                            {
                                return;
                            }

                            report = elapsed;
                        }

                        progress.Report(report);
                    }, null, ProgressInterval, ProgressInterval);
                }

                cancellation = cancellationToken.Register(() =>
                {
                    lock (_gate)
                    {
                        pending.Signal.TrySetResult();
                    }
                });
                _ownerWait = pending;
                opened = pending;
            }

            WaitChanged?.Invoke();
            return await ReceiveOwnerMessagesAsync(opened).ConfigureAwait(false);
        }
        finally
        {
            deadline?.Dispose();
            if (progressTimer is not null)
            {
                await progressTimer.DisposeAsync().ConfigureAwait(false);
            }

            cancellation.Dispose();
            try
            {
                if (tookWaiting || opened is not null)
                {
                    PublishChanges();
                }
            }
            finally
            {
                if (opened is not null)
                {
                    lock (_gate)
                    {
                        _ownerWait = null;
                    }

                    WaitChanged?.Invoke();
                }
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
            _ownerWait?.Signal.TrySetResult();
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
            if (wait is null)
            {
                _ownerWait?.Signal.TrySetResult();
            }
            else
            {
                wait.TrySetResult(new ChatAskResult(ChatAskOutcome.Answered, text));
            }
        }

        PublishChanges();
        return entry;
    }

    public IReadOnlyList<ChatEntry> TakeWaiting()
    {
        IReadOnlyList<ChatEntry> waiting;
        lock (_gate)
        {
            waiting = TakeWaitingUnderLock();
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

    internal string LabelWaiting(ChatEntry entry)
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
            if (_ownerWait is { Result: null } pending)
            {
                if (!pending.CancellationToken.IsCancellationRequested)
                {
                    pending.Result = new ChatWaitResult(ChatWaitOutcome.Ended, []);
                }

                pending.Signal.TrySetResult();
            }
        }

        PublishChanges();
    }

    private async Task<ChatWaitResult> ReceiveOwnerMessagesAsync(OwnerWait pending)
    {
        while (true)
        {
            Task signal;
            lock (_gate)
            {
                if (pending.Result is { } result)
                {
                    return result;
                }

                pending.CancellationToken.ThrowIfCancellationRequested();
                var messages = TakeWaitingUnderLock();
                if (messages.Count != 0)
                {
                    pending.Result = new ChatWaitResult(ChatWaitOutcome.Messages, messages);
                    return pending.Result;
                }

                // Another tool result may have delivered the entries before this wait woke up.
                if (pending.Signal.Task.IsCompleted)
                {
                    pending.Signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                }

                signal = pending.Signal.Task;
            }

            await signal.ConfigureAwait(false);
        }
    }

    private void ExpireWait(OwnerWait pending)
    {
        lock (_gate)
        {
            if (pending.Result is null && !pending.CancellationToken.IsCancellationRequested)
            {
                var messages = TakeWaitingUnderLock();
                pending.Result = new ChatWaitResult(messages.Count == 0 ? ChatWaitOutcome.NoMessages : ChatWaitOutcome.Messages, messages);
            }

            pending.Signal.TrySetResult();
        }
    }

    private IReadOnlyList<ChatEntry> TakeWaitingUnderLock()
    {
        List<ChatEntry>? waiting = null;
        for (var i = 0; i < _entries.Count; i++)
        {
            if (_entries[i].State == ChatState.Waiting)
            {
                (waiting ??= []).Add(ChangeState(i, ChatState.Seen));
            }
        }

        return waiting ?? (IReadOnlyList<ChatEntry>)[];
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
            throw new ChatRefusedException(ConnectionEnded);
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

    private sealed class OwnerWait(DateTimeOffset until, CancellationToken cancellationToken)
    {
        public DateTimeOffset Until { get; } = until;
        public CancellationToken CancellationToken { get; } = cancellationToken;
        public TaskCompletionSource Signal { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ChatWaitResult? Result { get; set; }
    }
}
