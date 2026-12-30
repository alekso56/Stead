using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using Rmb.ChatText;
using Rmb.Host.Control;
using Rmb.Host.Core;
using Rmb.Host.Files;
using Rmb.Tunnel;

namespace Rmb.Host.Presentation;

public enum ChatItemKind
{
    AiMessage,
    AiQuestion,
    OwnerMessage,
    OwnerAnswer,
    ToolCall,
}

/// <summary>One line of the Chat page's timeline (M3j-C1 §6.2).</summary>
public sealed record ChatItemViewModel(ChatItemKind Kind, DateTimeOffset Time, string Header, string Text)
{
    public IReadOnlyList<string> Choices { get; init; } = [];

    public string? QuestionId { get; init; }

    public bool CanAnswer { get; init; }

    public ActivityEntry? Activity { get; init; }

    /// <summary>The AI's text with its Markdown read; null when it is shown exactly as written (M3o-C3 §3.5).</summary>
    public IReadOnlyList<ChatBlock>? Blocks =>
        Kind is ChatItemKind.AiMessage or ChatItemKind.AiQuestion ? ChatMarkdown.Parse(Text) : null;
}

public sealed record ChatDeviceViewModel(string DeviceId, string Name, bool Connected, bool ChatOn, int Unread);

/// <summary>The Chat page (M3j-C1 §6.2).</summary>
public sealed class ChatViewModel : INotifyPropertyChanged, IDisposable
{
    public const string Note = "The AI can be wrong or misled. It can't approve anything here and never needs your passwords. What you write goes to the AI and its provider (Anthropic or OpenAI) and is kept for 90 days.";

    public const string EmptyText = "No messages yet. When the AI writes to you, it shows here.";
    public const string NameTakenText = "Chat is off because a shared server is named \"chat\". Rename that server to use chat.";

    private readonly IHostEngine _engine;
    private readonly PresentationContext _context = new();
    private readonly ObservableCollection<ChatItemViewModel> _items = [];
    private readonly ObservableCollection<object> _rows = [];
    private readonly HashSet<string> _seenAi = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _drafts = new(StringComparer.Ordinal);
    private HostSnapshot _snapshot;
    private IReadOnlyList<ChatDeviceViewModel> _devices = [];
    private string? _selectedDeviceId;
    private string _draft = string.Empty;
    private string? _problem;
    private string? _waitingText;
    private long _refreshVersion;
    private bool _isVisible;
    private bool _disposed;

    public ChatViewModel(IHostEngine engine)
    {
        _engine = engine;
        _snapshot = engine.Current;
        Items = new ReadOnlyObservableCollection<ChatItemViewModel>(_items);
        Rows = new ReadOnlyObservableCollection<object>(_rows);
        engine.Changed += OnSnapshotChanged;
        engine.ChatChanged += OnChatChanged;
        ApplySnapshot(engine.Current);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<ChatDeviceViewModel> Devices => _devices;

    public ChatDeviceViewModel? SelectedDevice => Devices.FirstOrDefault(device => device.DeviceId == SelectedDeviceId);

    public bool HasDevicePicker => Devices.Count > 1;

    public string? SelectedDeviceId
    {
        get => _selectedDeviceId;
        set
        {
            var selected = Devices.Any(device => device.DeviceId == value) ? value : Devices.FirstOrDefault()?.DeviceId;
            if (_selectedDeviceId != selected)
            {
                if (_selectedDeviceId is { } prior && Devices.Any(device => device.DeviceId == prior))
                {
                    _drafts[prior] = Draft;
                }

                var draft = _selectedDeviceId is null && selected is not null
                    ? Draft : selected is null ? string.Empty : _drafts.GetValueOrDefault(selected, string.Empty);
                _selectedDeviceId = selected;
                RefreshWaitingText();
                Draft = draft;
                SetProblem(null);
                RefreshItems();
                Notify(nameof(SelectedDeviceId), nameof(SelectedDevice), nameof(CanSend), nameof(ComposerHint));
            }

            if (IsVisible)
            {
                ClearSelectedUnread();
            }
        }
    }

    public IReadOnlyList<ChatItemViewModel> Items { get; }

    /// <summary>Messages, and the tool calls between them folded into groups (M3o-C3 §3.1).</summary>
    public ReadOnlyObservableCollection<object> Rows { get; }

    public bool IsEmpty => Items.Count == 0;

    public string Draft
    {
        get => _draft;
        set
        {
            if (_draft != value)
            {
                _draft = value;
                Notify(nameof(Draft), nameof(CanSend), nameof(ComposerHint));
            }
        }
    }

    public bool CanSend => SelectedDevice?.ChatOn == true
        && !string.IsNullOrWhiteSpace(Draft) && Draft.Length <= ChatLimits.MaxText;

    public string ComposerHint => SelectedDevice switch
    {
        null => "When an AI connects, you can write to it here.",
        { ChatOn: false } when _snapshot.ChatNameTaken => NameTakenText,
        { ChatOn: false } device => $"Chat is off in {device.Name}'s Bridge, or that Bridge is older than 0.3.5.",
        _ when Draft.Length > ChatLimits.MaxText => "The message is longer than 2,000 characters. Shorten it.",
        _ => string.Empty,
    };

    public string? Problem => _problem;

    /// <summary>"The AI is waiting for your reply (until HH:mm)" for the selected device, or null (M3l-C1 §3).</summary>
    public string? WaitingText => _waitingText;

    public int UnreadTotal => Devices.Sum(device => device.Unread);

    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (_isVisible != value)
            {
                _isVisible = value;
                if (value)
                {
                    ClearSelectedUnread();
                }

                Notify(nameof(IsVisible));
            }
        }
    }

    public void Send()
    {
        if (CanSend && SelectedDeviceId is { } deviceId)
        {
            var result = _engine.SendChat(deviceId, Draft);
            if (result.Sent)
            {
                Draft = string.Empty;
            }

            SetProblem(result.Sent ? null : result.Problem);
        }
    }

    public void Answer(string questionId, string text)
    {
        if (SelectedDeviceId is { } deviceId)
        {
            var result = _engine.AnswerChat(deviceId, questionId, text);
            SetProblem(result.Sent ? null : result.Problem);
        }
    }

    /// <summary>A picture an AI message names, read only from the shared folders (M3o-C3 §2.2).</summary>
    public Task<SharedImage> ReadPictureAsync(string path, CancellationToken cancellationToken) => _engine.ReadChatPictureAsync(path, cancellationToken);

    public async Task RefreshAsync()
    {
        var selected = SelectedDevice;
        if (selected is null || _disposed)
        {
            return;
        }

        var version = ++_refreshVersion;
        var timeline = await Task.Run(() => BuildTimeline(selected));
        if (!_disposed && version == _refreshVersion)
        {
            ApplyTimeline(timeline);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _engine.Changed -= OnSnapshotChanged;
        _engine.ChatChanged -= OnChatChanged;
    }

    private void OnSnapshotChanged(HostSnapshot snapshot) => _context.Run(() =>
    {
        if (!_disposed)
        {
            ApplySnapshot(snapshot);
        }
    });

    private void OnChatChanged(ConnectedDevice device, ChatEntry entry) => _context.Run(() =>
    {
        if (_disposed || !Devices.Any(listed => listed.DeviceId == device.DeviceId))
        {
            return;
        }

        if (entry.From == ChatFrom.Ai && _seenAi.Add(entry.Id) && !(IsVisible && SelectedDeviceId == device.DeviceId))
        {
            UpdateUnread(device.DeviceId, count => count + 1);
        }

        if (device.DeviceId == SelectedDeviceId)
        {
            RefreshItems();
        }
    });

    private void ApplySnapshot(HostSnapshot snapshot)
    {
        var previous = _snapshot;
        var selected = SelectedDevice;
        _snapshot = snapshot;
        var paired = snapshot.PairedDevices.Select(device => device.DeviceId).ToHashSet(StringComparer.Ordinal);
        var unread = Devices.ToDictionary(device => device.DeviceId, device => device.Unread, StringComparer.Ordinal);
        var devices = snapshot.Sessions.Where(device => paired.Contains(device.DeviceId))
            .Select(device => new ChatDeviceViewModel(device.DeviceId, device.Name, true,
                snapshot.ChatDevices.Contains(device.DeviceId, StringComparer.Ordinal), unread.GetValueOrDefault(device.DeviceId)))
            .ToArray();

        if (!_devices.SequenceEqual(devices))
        {
            foreach (var id in _drafts.Keys.Where(id => devices.All(device => device.DeviceId != id)).ToArray())
            {
                _drafts.Remove(id);
            }

            var oldTotal = UnreadTotal;
            _devices = devices;
            SelectedDeviceId = _selectedDeviceId;
            if (selected?.DeviceId == SelectedDevice?.DeviceId && selected != SelectedDevice)
            {
                RefreshItems();
            }

            Notify(nameof(Devices), nameof(HasDevicePicker), nameof(SelectedDevice), nameof(CanSend), nameof(ComposerHint));
            if (oldTotal != UnreadTotal)
            {
                Notify(nameof(UnreadTotal));
            }
        }
        else if (previous.ChatNameTaken != snapshot.ChatNameTaken)
        {
            Notify(nameof(ComposerHint));
        }

        RefreshWaitingText();
    }

    private void RefreshWaitingText()
    {
        var wait = _snapshot.ChatWaits.FirstOrDefault(wait => wait.DeviceId == _selectedDeviceId);
        var text = wait is null ? null
            : $"The AI is waiting for your reply (until {wait.Until.ToString("HH:mm", CultureInfo.InvariantCulture)})";
        if (_waitingText != text)
        {
            _waitingText = text;
            Notify(nameof(WaitingText));
        }
    }

    private void ClearSelectedUnread()
    {
        if (SelectedDevice is { Unread: > 0 } selected)
        {
            UpdateUnread(selected.DeviceId, _ => 0);
        }
    }

    private void UpdateUnread(string deviceId, Func<int, int> update)
    {
        _devices = Devices.Select(device => device.DeviceId == deviceId
            ? device with { Unread = update(device.Unread) } : device).ToArray();
        Notify(nameof(Devices), nameof(UnreadTotal));
    }

    private void RefreshItems()
    {
        _refreshVersion++;
        ApplyTimeline(SelectedDevice is { } device ? BuildTimeline(device) : []);
    }

    // Messages, tool calls and the AI's names for its work, in the order they happened.
    private IReadOnlyList<object> BuildTimeline(ChatDeviceViewModel device)
    {
        var entries = _engine.ReadChat(device.DeviceId);
        if (entries.Count == 0)
        {
            return [];
        }

        var activity = _engine.ReadActivity().Where(entry => entry.DeviceId == device.DeviceId && entry.Time >= entries[0].Time)
            .Select(entry => (entry.Time, Element: entry.Server == ChatServer.Name ? WorkTitle(entry) : (object?)ToolItem(entry)))
            .Where(item => item.Element is not null);
        return entries.Select(entry => (entry.Time, Element: (object?)ChatItem(entry, device))).Concat(activity)
            .OrderBy(item => item.Time).Select(item => item.Element!).ToArray();
    }

    private static WorkName? WorkTitle(ActivityEntry entry)
    {
        if (entry.Tool != ChatServer.SetWorkTitle || entry.Result != "ok")
        {
            return null;
        }

        try
        {
            using var arguments = JsonDocument.Parse(entry.Arguments);
            return arguments.RootElement.ValueKind == JsonValueKind.Object
                && arguments.RootElement.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String
                && ChatMarkdown.WithoutDirectionMarks(title.GetString()!) is { Length: > 0 } name ? new WorkName(name) : null;
        }
        catch (JsonException)
        {
            // Redaction can cut recorded arguments short.
            return null;
        }
    }

    private static ChatItemViewModel ChatItem(ChatEntry entry, ChatDeviceViewModel device)
    {
        var time = entry.Time.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (entry.From == ChatFrom.Ai)
        {
            var header = $"AI on {device.Name} · {time}";
            return entry.Kind == ChatKind.Question
                ? new ChatItemViewModel(ChatItemKind.AiQuestion, entry.Time, header, entry.Text)
                {
                    QuestionId = entry.Id,
                    Choices = entry.Choices,
                    CanAnswer = entry.State == ChatState.Open && device.ChatOn,
                }
                : new ChatItemViewModel(ChatItemKind.AiMessage, entry.Time, header, entry.Text);
        }

        var state = entry.State switch
        {
            ChatState.Waiting => "Waiting",
            ChatState.Seen => "Seen by the AI",
            _ => "Not delivered",
        };
        var kind = entry.Kind == ChatKind.Answer ? ChatItemKind.OwnerAnswer : ChatItemKind.OwnerMessage;
        return new ChatItemViewModel(kind, entry.Time, $"You · {time} · {state}", entry.Text);
    }

    private static ChatItemViewModel ToolItem(ActivityEntry entry) =>
        new(ChatItemKind.ToolCall, entry.Time, string.Empty, ToolCallViewModel.TextOf(entry)) { Activity = entry };

    private void ApplyTimeline(IReadOnlyList<object> timeline)
    {
        var rowsChanged = Sync(_rows, BuildRows(timeline), (left, right) => ReferenceEquals(left, right)
            || (left is ChatItemViewModel item && right is ChatItemViewModel other && SameItem(item, other)));
        if (Sync(_items, timeline.OfType<ChatItemViewModel>().ToArray(), SameItem) || rowsChanged)
        {
            Notify(nameof(Items), nameof(IsEmpty));
        }
    }

    // A group keeps its object while its first call stays the same, so what the owner opened stays open.
    private List<object> BuildRows(IReadOnlyList<object> timeline)
    {
        var previous = _rows.OfType<ToolGroupViewModel>().DistinctBy(group => group.First).ToDictionary(group => group.First);
        var rows = new List<object>();
        var calls = new List<ActivityEntry>();
        string? name = null;
        foreach (var element in timeline)
        {
            if (element is ChatItemViewModel { Activity: { } call })
            {
                calls.Add(call);
                continue;
            }

            EndGroup();
            name = (element as WorkName)?.Name;
            if (element is ChatItemViewModel)
            {
                rows.Add(element);
            }
        }

        EndGroup();
        return rows;

        void EndGroup()
        {
            if (calls.Count > 0)
            {
                var group = previous.Remove(calls[0], out var existing) ? existing : new ToolGroupViewModel();
                group.Update(calls.ToArray(), name);
                rows.Add(group);
                calls.Clear();
            }
        }
    }

    private static bool Sync<T>(ObservableCollection<T> shown, IReadOnlyList<T> items, Func<T, T, bool> same)
    {
        var first = 0;
        while (first < Math.Min(shown.Count, items.Count) && same(shown[first], items[first]))
        {
            first++;
        }

        if (first == shown.Count && first == items.Count)
        {
            return false;
        }

        // Retain unchanged containers, including an open question's reply box and any text selection.
        var oldEnd = shown.Count;
        var newEnd = items.Count;
        while (oldEnd > first && newEnd > first && same(shown[oldEnd - 1], items[newEnd - 1]))
        {
            oldEnd--;
            newEnd--;
        }

        for (var i = oldEnd - 1; i >= first; i--)
        {
            shown.RemoveAt(i);
        }

        for (var i = first; i < newEnd; i++)
        {
            shown.Insert(i, items[i]);
        }

        return true;
    }

    private static bool SameItem(ChatItemViewModel left, ChatItemViewModel right) =>
        left.Choices.SequenceEqual(right.Choices) && left with { Choices = right.Choices } == right;

    private void SetProblem(string? problem)
    {
        if (_problem != problem)
        {
            _problem = problem;
            Notify(nameof(Problem));
        }
    }

    private void Notify(params string[] names)
    {
        foreach (var name in names)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    private sealed record WorkName(string Name);
}
