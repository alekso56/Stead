using Rmb.Tunnel;

namespace Rmb.Bridge.App;

/// <summary>Each PC's chat entries, in memory only (contract M3j-C1 §7.2).</summary>
public sealed class BridgeChatLog
{
    public const int MaxPerPc = 500;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, List<ChatEntry>> _entries = new(StringComparer.Ordinal);

    public event Action<string>? Changed;

    public void Upsert(string alias, ChatEntry entry)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(alias, out var conversation))
            {
                conversation = [];
                _entries.Add(alias, conversation);
            }

            var index = conversation.FindIndex(previous => previous.Id == entry.Id);
            if (index >= 0)
            {
                conversation[index] = entry;
            }
            else
            {
                conversation.Add(entry);
                if (conversation.Count > MaxPerPc)
                {
                    conversation.RemoveAt(0);
                }
            }
        }

        Changed?.Invoke(alias);
    }

    public IReadOnlyList<ChatEntry> For(string alias)
    {
        lock (_gate)
        {
            return _entries.TryGetValue(alias, out var conversation) ? conversation.ToArray() : [];
        }
    }

    public void Remove(string alias)
    {
        lock (_gate)
        {
            _entries.Remove(alias);
        }

        Changed?.Invoke(alias);
    }

    internal void UpdateAliases(IReadOnlyList<(string OldAlias, string? NewAlias)> changes)
    {
        // Vacate every old alias first, in case an alias was reused between target reloads.
        lock (_gate)
        {
            var moved = new List<(string Alias, List<ChatEntry> Conversation)>();
            foreach (var (oldAlias, newAlias) in changes)
            {
                if (_entries.Remove(oldAlias, out var conversation) && newAlias is not null)
                {
                    moved.Add((newAlias, conversation));
                }
            }

            foreach (var (alias, conversation) in moved)
            {
                _entries.Add(alias, conversation);
            }
        }

        foreach (var alias in changes.SelectMany(change => new[] { change.OldAlias, change.NewAlias }).OfType<string>().Distinct(StringComparer.Ordinal))
        {
            Changed?.Invoke(alias);
        }
    }
}
