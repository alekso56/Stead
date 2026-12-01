using System.Text.Json;
using Rmb.Host.Control;
using Rmb.Host.Core;
using Rmb.Host.Discovery;
using Rmb.Host.Files;
using Rmb.Host.Servers;
using Rmb.RelayClient;

namespace Rmb.Host;

internal sealed class HostDiscovery(HostSettings settings, SharedFolders sharedFolders, Action<string> write,
    IReadOnlyList<AddedServerEntry>? added = null)
{
    private const string ChoicesFile = "shared-discovered.json";
    private readonly string _choicesPath = Path.Combine(settings.DataDirectory, ChoicesFile);
    private readonly UserFolders _folders = settings.DiscoveryProfile is { } profile
        ? UserFolders.UnderProfile(profile)
        : UserFolders.Current();

    private DiscoveryResult _scan = new([], []);
    private Dictionary<string, ConfiguredServer?> _choices = new(StringComparer.Ordinal);
    private IReadOnlyList<AddedServerEntry> _added = added ?? [];

    public HostCatalog Restore()
    {
        _scan = ReadScan();
        foreach (var id in ReadChoices().Distinct(StringComparer.Ordinal))
        {
            if (id is null)
            {
                throw new JsonException($"Expected a discovery ID in '{_choicesPath}'.");
            }

            var candidate = Find(id);
            if (candidate is null)
            {
                write($"MISSING {id}");
            }
            else if (candidate.NotShareableReason is { } reason)
            {
                write($"NOT SHAREABLE {id} {candidate.Name} {reason}");
            }

            _choices.Add(id, candidate is { NotShareableReason: null } ? candidate.Server : null);
        }

        return CreateCatalog(_choices);
    }

    public IEnumerable<string> SecretValues() => _scan.Servers.SelectMany(candidate => candidate.Server.SecretValues());

    public DiscoveryResult Scan(ActivityLog activity)
    {
        _scan = ReadScan();
        activity.AddSecrets(SecretValues());
        // The scan result is public. Its configuration collections must not alias the catalog.
        var servers = _scan.Servers.Select(candidate =>
        {
            var server = candidate.Server;
            return candidate with
            {
                Sources = Array.AsReadOnly(candidate.Sources.ToArray()),
                Server = server with
                {
                    Args = server.Args?.ToArray(),
                    Env = server.Env is { } env ? new Dictionary<string, string>(env, env.Comparer) : null,
                    Headers = server.Headers is { } headers ? new Dictionary<string, string>(headers, headers.Comparer) : null,
                },
            };
        });
        return new DiscoveryResult(Array.AsReadOnly(servers.ToArray()), Array.AsReadOnly(_scan.Problems.ToArray()));
    }

    public IReadOnlyList<DiscoveryStatus> Describe() => _scan.Servers.Select(candidate =>
        new DiscoveryStatus(new DiscoveredItem(candidate.Id, candidate.Name, Array.AsReadOnly(candidate.Sources.ToArray()),
            _choices.GetValueOrDefault(candidate.Id) is not null, NameIsAdded(candidate.Name) ? "name is in use" : candidate.NotShareableReason),
            _choices.GetValueOrDefault(candidate.Id) is { } active && !NameIsAdded(active.Name) ? active : null)).ToArray();

    public IEnumerable<string> SharedNames() => _choices.Values.OfType<ConfiguredServer>().Select(server => server.Name);

    public HostCatalog ReplaceAddedServers(IReadOnlyList<AddedServerEntry> entries)
    {
        var catalog = CatalogWithAddedServers(entries);
        _added = entries;
        return catalog;
    }

    public HostCatalog CatalogWithAddedServers(IReadOnlyList<AddedServerEntry> entries) =>
        new(settings, sharedFolders, _choices.Values.OfType<ConfiguredServer>(), entries);

    private bool NameIsAdded(string name) => _added.Any(entry => entry.Server.Name == name);

    public HostCatalog? Share(string id)
    {
        if (Find(id) is not { NotShareableReason: null } candidate || NameIsAdded(candidate.Name))
        {
            write($"UNKNOWN {id}");
            return null;
        }

        var choices = new Dictionary<string, ConfiguredServer?>(_choices, StringComparer.Ordinal)
        {
            [id] = candidate.Server,
        };
        write($"WARNING {candidate.Name} runs with your rights and can reach your local network");
        return SaveChoices(choices, $"SHARED {id} {candidate.Name}");
    }

    public HostCatalog? Unshare(string id)
    {
        var candidate = Find(id);
        if (!_choices.TryGetValue(id, out var active) && candidate is null)
        {
            write($"UNKNOWN {id}");
            return null;
        }

        var choices = new Dictionary<string, ConfiguredServer?>(_choices, StringComparer.Ordinal);
        choices.Remove(id);
        var name = active?.Name ?? candidate?.Name ?? id;
        return SaveChoices(choices, $"UNSHARED {id} {name}");
    }

    private string[] ReadChoices()
    {
        try
        {
            return DeviceStorage.ReadList<string>(_choicesPath);
        }
        catch (DirectoryNotFoundException)
        {
            // On first run the data directory can be created later by DeviceIdentity.
            return [];
        }
    }

    private DiscoveryResult ReadScan()
    {
        var result = ServerDiscovery.Scan(_folders);
        var ambiguousIds = result.Servers.CountBy(candidate => candidate.Id, StringComparer.Ordinal)
            .Where(count => count.Value > 1).Select(count => count.Key).ToHashSet(StringComparer.Ordinal);
        if (ambiguousIds.Count == 0)
        {
            return result;
        }

        // An ID is the only persisted evidence of the owner's choice, so it must resolve uniquely.
        return result with
        {
            Servers = result.Servers.Select(candidate => ambiguousIds.Contains(candidate.Id)
                ? candidate with { NotShareableReason = "discovery ID is ambiguous" }
                : candidate).ToArray(),
        };
    }

    private DiscoveredServer? Find(string id) => _scan.Servers.FirstOrDefault(candidate => candidate.Id == id);

    private HostCatalog CreateCatalog(Dictionary<string, ConfiguredServer?> choices) =>
        new(settings, sharedFolders, choices.Values.OfType<ConfiguredServer>(), _added);

    private HostCatalog SaveChoices(Dictionary<string, ConfiguredServer?> choices, string confirmation)
    {
        var catalog = CreateCatalog(choices);
        DeviceStorage.Write(_choicesPath, choices.Keys.ToArray());
        _choices = choices;
        write(confirmation);
        return catalog;
    }
}

internal sealed record DiscoveryStatus(DiscoveredItem Item, ConfiguredServer? ActiveServer);
