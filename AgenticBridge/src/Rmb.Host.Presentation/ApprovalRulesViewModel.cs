using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using Rmb.Host.Control;
using Rmb.Host.Core;

namespace Rmb.Host.Presentation;

public sealed class ApprovalRulesViewModel : INotifyPropertyChanged
{
    private readonly IHostEngine _engine;
    private readonly PresentationContext _context = new();

    public ApprovalRulesViewModel(IHostEngine engine)
    {
        _engine = engine;
        _engine.Changed += OnEngineChanged;
        UpdateRows(_engine.Current.Rules);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Heading => "Allowed without asking";

    public ObservableCollection<ApprovalRuleRow> Rows { get; } = [];

    public bool IsEmpty => Rows.Count == 0;

    public string EmptyText => "Nothing is allowed without asking.";

    private void OnEngineChanged(HostSnapshot _) => _context.Run(() => UpdateRows(_engine.Current.Rules));

    private void UpdateRows(IReadOnlyList<ApprovalRule> rules)
    {
        if (Rows.Select(row => row.Rule).SequenceEqual(rules))
        {
            return;
        }

        var wasEmpty = IsEmpty;
        var currentRules = rules.ToHashSet();
        for (var index = Rows.Count - 1; index >= 0; index--)
        {
            if (!currentRules.Contains(Rows[index].Rule))
            {
                Rows.RemoveAt(index);
            }
        }

        for (var index = 0; index < rules.Count; index++)
        {
            var rule = rules[index];
            if (index == Rows.Count || Rows[index].Rule != rule)
            {
                var existingRow = Rows.FirstOrDefault(row => row.Rule == rule);
                if (existingRow is not null)
                {
                    Rows.Move(Rows.IndexOf(existingRow), index);
                }
                else
                {
                    Rows.Insert(index, new ApprovalRuleRow(rule, _engine.RemoveRule));
                }
            }
        }

        if (wasEmpty != IsEmpty)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEmpty)));
        }
    }
}

public sealed class ApprovalRuleRow
{
    internal ApprovalRuleRow(ApprovalRule rule, Action<string> remove)
    {
        Rule = rule;
        Text = $"{rule.Command ?? rule.Tool} · {ToolCallText.ServerName(rule.Server)} · {rule.DeviceName}";
        Remove = new ViewModelCommand(() => remove(Id));
    }

    internal ApprovalRule Rule { get; }

    public string Id => Rule.Id;

    public string Text { get; }

    public ICommand Remove { get; }
}
