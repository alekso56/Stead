using System.Collections.Specialized;
using System.ComponentModel;

namespace Rmb.Bridge.Presentation;

/// <summary>One paired target as the Bridge window lists it.</summary>
public sealed record PcRow(string Alias, string DeviceName, string StatusText)
{
    public string ToolsText => $"Tools named {Alias}_…";

    /// <summary>The PC's chat state (contract M3j-C1 §7.4).</summary>
    public string ChatText { get; init; } = "";

    public bool CanOpenChat { get; init; }
}

public sealed class PcsViewModel : INotifyPropertyChanged
{
    public PcsViewModel(IReadOnlyList<PcRow> rows)
    {
        Rows = rows;
        if (rows is INotifyCollectionChanged observableRows)
        {
            observableRows.CollectionChanged += (_, _) =>
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Rows)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<PcRow> Rows { get; }
}
