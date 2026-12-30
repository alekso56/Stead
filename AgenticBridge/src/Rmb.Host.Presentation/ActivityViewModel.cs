using System.ComponentModel;
using System.Text.Json;
using Rmb.Host.Control;
using Rmb.Host.Core;

namespace Rmb.Host.Presentation;

public enum ActivityFilter
{
    All,
    DecidedByYou,
    Denied,
}

public sealed record ActivityRowViewModel(DateTimeOffset When, string What, string Details, string DecidedByText, string ResultText)
{
    /// <summary>The folder a Terminal command ran in, when the request named one; null otherwise (M3f-C3 §8).</summary>
    public string? Folder { get; init; }

    /// <summary>The command laid out one step per line for display (M3h-C4 §4).</summary>
    public string DisplayDetails { get; init; } = Details;
}

public sealed class ActivityViewModel(IHostEngine engine) : INotifyPropertyChanged
{
    private IReadOnlyList<(ActivityEntry Entry, ActivityRowViewModel Row)> _activity = [];
    private IReadOnlyList<ActivityRowViewModel> _rows = [];
    private ActivityFilter _filter;
    private string _search = string.Empty;
    private bool _isLoading;
    private long _refreshVersion;

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<ActivityRowViewModel> Rows => _rows;

    public ActivityFilter Filter
    {
        get => _filter;
        set
        {
            if (value != _filter)
            {
                _filter = value;
                UpdateRows();
                NotifyChanged(nameof(Filter));
            }
        }
    }

    public string Search
    {
        get => _search;
        set
        {
            var search = value ?? string.Empty;
            if (search != _search)
            {
                _search = search;
                UpdateRows();
                NotifyChanged(nameof(Search));
            }
        }
    }

    public void Refresh()
    {
        _activity = engine.ReadActivity()
            .OrderByDescending(entry => entry.Time)
            .Select(entry => (entry, CreateRow(entry)))
            .ToArray();
        UpdateRows();
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (_isLoading != value)
            {
                _isLoading = value;
                NotifyChanged(nameof(IsLoading));
            }
        }
    }

    public async Task RefreshAsync()
    {
        var version = Interlocked.Increment(ref _refreshVersion);
        IsLoading = true;
        try
        {
            var activity = await Task.Run(() => engine.ReadActivity()
                .OrderByDescending(entry => entry.Time)
                .Select(entry => (entry, CreateRow(entry)))
                .ToArray());

            // Keep publication on the caller's context; an older read must never replace a newer one.
            if (version == Volatile.Read(ref _refreshVersion))
            {
                _activity = activity;
                UpdateRows();
            }
        }
        finally
        {
            if (version == Volatile.Read(ref _refreshVersion))
            {
                IsLoading = false;
            }
        }
    }

    public int Export(string path) => engine.ExportActivity(path);

    public int FindCall(ActivityEntry entry)
    {
        foreach (var (candidate, row) in _activity)
        {
            if (candidate == entry)
            {
                for (var i = 0; i < Rows.Count; i++)
                {
                    if (ReferenceEquals(Rows[i], row))
                    {
                        return i;
                    }
                }
            }
        }

        return -1;
    }

    private void UpdateRows()
    {
        var query = _search.Trim();
        var matching = new List<ActivityRowViewModel>();
        foreach (var (entry, row) in _activity)
        {
            if (MatchesFilter(entry) &&
                (row.What.Contains(query, StringComparison.OrdinalIgnoreCase) || row.Details.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || row.Folder?.Contains(query, StringComparison.OrdinalIgnoreCase) == true))
            {
                matching.Add(row);
            }
        }

        if (!_rows.SequenceEqual(matching))
        {
            _rows = matching.AsReadOnly();
            NotifyChanged(nameof(Rows));
        }
    }

    private bool MatchesFilter(ActivityEntry entry) => _filter switch
    {
        ActivityFilter.DecidedByYou => entry.DecidedBy is "owner" or "grant",
        ActivityFilter.Denied => entry.Decision == "denied",
        _ => true,
    };

    internal static ActivityRowViewModel CreateRow(ActivityEntry entry)
    {
        var details = ToolCallText.Details(entry.Server, entry.Tool, entry.Arguments);
        return new ActivityRowViewModel(
            entry.Time,
            ToolCallText.What(entry.Server, entry.Tool),
            details,
            DecisionText(entry),
            entry.Result switch
            {
                "ok" => "Done",
                "error" => "Failed",
                "denied" => "Denied",
                _ => entry.Result,
            })
        {
            Folder = CommandFolder(entry),
            DisplayDetails = CommandDisplayDetails(entry, details),
        };
    }

    private static string CommandDisplayDetails(ActivityEntry entry, string details)
    {
        if (entry.Server != "terminal" || entry.Tool != "run_command")
        {
            return details;
        }

        try
        {
            using var arguments = JsonDocument.Parse(entry.Arguments);
            return arguments.RootElement.ValueKind == JsonValueKind.Object
                && arguments.RootElement.TryGetProperty("command", out var command)
                && command.ValueKind == JsonValueKind.String ? CommandLayout.Format(command.GetString()!) : details;
        }
        catch (JsonException)
        {
            // Keep the available details when redaction left incomplete JSON.
            return details;
        }
    }

    private static string? CommandFolder(ActivityEntry entry)
    {
        if (entry.Server != "terminal" || entry.Tool != "run_command")
        {
            return null;
        }

        try
        {
            using var arguments = JsonDocument.Parse(entry.Arguments);
            return arguments.RootElement.ValueKind == JsonValueKind.Object
                && arguments.RootElement.TryGetProperty("workingDirectory", out var folder)
                && folder.ValueKind == JsonValueKind.String ? folder.GetString() : null;
        }
        catch (JsonException)
        {
            // Redaction can cut recorded arguments short; do not infer a folder from incomplete JSON.
            return null;
        }
    }

    private static string DecisionText(ActivityEntry entry) => entry.DecidedBy switch
    {
        "mode" => "Allowed without asking",
        "grant" => "You allowed until disconnect",
        "rule" => "You always allow this",
        "owner" => entry.Decision == "allowed" ? "You allowed once" : "You denied",
        "timeout" => "No answer in 2 minutes",
        "policy" => entry.Decision == "allowed" ? "Allowed by your settings" : "Denied by your settings",
        _ => entry.DecidedBy,
    };

    private void NotifyChanged(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
