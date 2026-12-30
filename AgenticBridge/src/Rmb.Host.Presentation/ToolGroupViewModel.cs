using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using Rmb.Host.Control;

namespace Rmb.Host.Presentation;

/// <summary>One folded tool call on the Chat page (M3o-C3 §3.3).</summary>
public sealed class ToolCallViewModel : INotifyPropertyChanged
{
    private readonly ActivityRowViewModel _row;
    private bool _isExpanded;

    internal ToolCallViewModel(ActivityEntry activity)
    {
        Activity = activity;
        _row = ActivityViewModel.CreateRow(activity);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Text => TextOf(Activity);

    /// <summary>Laid out one step per line, as on the Activity page.</summary>
    public string Details => _row.DisplayDetails;

    public string? Folder => _row.Folder;

    public string OutcomeText => $"{_row.DecidedByText} · {_row.ResultText}";

    public bool HasProblem => IsDenied(Activity) || IsFailed(Activity);

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded != value)
            {
                _isExpanded = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
            }
        }
    }

    public ActivityEntry Activity { get; }

    internal static string TextOf(ActivityEntry entry)
    {
        var what = ToolCallText.What(entry.Server, entry.Tool);
        var details = ToolCallText.Details(entry.Server, entry.Tool, entry.Arguments);
        return details.Length == 0 ? what : $"{what} · {details}";
    }

    internal static bool IsDenied(ActivityEntry entry) => entry.Decision == "denied";

    internal static bool IsFailed(ActivityEntry entry) => !IsDenied(entry) && entry.Result == "error";
}

/// <summary>The tool calls between two messages, folded into one line (M3o-C3 §3.2).</summary>
public sealed class ToolGroupViewModel : INotifyPropertyChanged
{
    private const int CallsAtATime = 50;
    private const int NamedServers = 3;

    private readonly ViewModelCommand _showMore;
    private readonly Dictionary<ActivityEntry, ToolCallViewModel> _created = [];
    private IReadOnlyList<ActivityEntry> _entries = [];
    private IReadOnlyList<ToolCallViewModel>? _calls;
    private int _shown = CallsAtATime;
    private bool _isExpanded;

    internal ToolGroupViewModel() => _showMore = new ViewModelCommand(ShowMoreCalls, () => _entries.Count > _shown);

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Title { get; private set; } = string.Empty;

    public string TimeText { get; private set; } = string.Empty;

    /// <summary>"1 denied, 2 failed", or empty.</summary>
    public string ProblemText { get; private set; } = string.Empty;

    /// <summary>One call without a name from the AI: the line is the call itself.</summary>
    public bool IsSingle { get; private set; }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded != value)
            {
                _isExpanded = value;
                Notify(nameof(IsExpanded));
            }
        }
    }

    /// <summary>The calls shown now; made when they are first asked for.</summary>
    public IReadOnlyList<ToolCallViewModel> Calls => _calls ??= Array.AsReadOnly(_entries.Take(_shown).Select(Create).ToArray());

    public string MoreText => _entries.Count > _shown ? $"Show {Math.Min(CallsAtATime, _entries.Count - _shown)} more" : string.Empty;

    public ICommand ShowMore => _showMore;

    internal ActivityEntry First => _entries[0];

    /// <param name="name">The AI's own name for the work; null when it gave none.</param>
    internal void Update(IReadOnlyList<ActivityEntry> entries, string? name)
    {
        var title = TitleOf(entries, name);
        if (Title == title && _entries.SequenceEqual(entries))
        {
            return;
        }

        _entries = entries;
        _calls = null;
        Title = title;
        IsSingle = entries.Count == 1 && name is null;
        var (first, last) = (TimeOf(entries[0]), TimeOf(entries[^1]));
        TimeText = first == last ? first : $"{first}–{last}";
        ProblemText = string.Join(", ", new[]
        {
            (Count: entries.Count(ToolCallViewModel.IsDenied), Word: "denied"),
            (Count: entries.Count(ToolCallViewModel.IsFailed), Word: "failed"),
        }.Where(problem => problem.Count > 0).Select(problem => $"{problem.Count} {problem.Word}"));
        Notify(nameof(Title), nameof(TimeText), nameof(ProblemText), nameof(IsSingle), nameof(Calls), nameof(MoreText));
        _showMore.RaiseCanExecuteChanged();
    }

    // The number and the servers are RemoteHelp's own, also next to the AI's name.
    private static string TitleOf(IReadOnlyList<ActivityEntry> entries, string? name)
    {
        if (entries.Count == 1 && name is null)
        {
            return ToolCallViewModel.TextOf(entries[0]);
        }

        var servers = entries.Select(entry => ToolCallText.ServerName(entry.Server)).Distinct(StringComparer.Ordinal).ToArray();
        var more = servers.Length > NamedServers ? $" +{servers.Length - NamedServers}" : string.Empty;
        var counted = $"{entries.Count} {(entries.Count == 1 ? "action" : "actions")} · {string.Join(", ", servers.Take(NamedServers))}{more}";
        return name is null ? counted : $"“{name}” · {counted}";
    }

    private static string TimeOf(ActivityEntry entry) => entry.Time.ToString("HH:mm", CultureInfo.InvariantCulture);

    private ToolCallViewModel Create(ActivityEntry entry)
    {
        if (!_created.TryGetValue(entry, out var call))
        {
            call = new ToolCallViewModel(entry);
            _created.Add(entry, call);
        }

        return call;
    }

    private void ShowMoreCalls()
    {
        _shown += CallsAtATime;
        _calls = null;
        Notify(nameof(Calls), nameof(MoreText));
        _showMore.RaiseCanExecuteChanged();
    }

    private void Notify(params string[] names)
    {
        foreach (var name in names)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}
