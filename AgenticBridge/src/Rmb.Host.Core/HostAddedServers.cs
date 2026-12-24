using System.Text.Json;
using Rmb.Host.Control;
using Rmb.Host.Servers;

namespace Rmb.Host.Core;

public sealed partial class HostEngine
{
    private AddedServerStore? _addedStore;
    private AddedServerEntry[] _addedServers = [];
    private int _pendingServerResults;

    public ServerChangeResult AddServer(ServerDraft draft) => ChangeAddedServer("add_server", draft.Name, draft, null, false);

    public ServerChangeResult ChangeServer(string name, ServerDraft draft) => ChangeAddedServer("change_server", name, draft, null, false);

    public ServerChangeResult RemoveServer(string name) => ChangeAddedServer("remove_server", name, null, null, false);

    public ServerDraft? GetServerDraft(string name)
    {
        lock (_discoveryGate)
        {
            return _addedServers.FirstOrDefault(entry => entry.Server.Name == name) is { } entry
                ? CopyDraft(AddedServerRules.ToDraft(entry.Server)) : null;
        }
    }

    internal IReadOnlyList<AddedServerEntry> ListAddedServers()
    {
        lock (_discoveryGate)
        {
            // The console needs metadata only. Do not expose mutable configuration collections.
            return _addedServers.Select(entry => entry with { Server = CopyServer(entry.Server) }).ToArray();
        }
    }

    internal ServerChangeResult CheckAiServerChange(string tool, string name, ServerDraft? draft)
    {
        lock (_discoveryGate)
        {
            return CheckServerChange(tool, name, draft, ai: true);
        }
    }

    internal ServerChangeResult ChangeAiServer(string tool, string name, ServerDraft? draft, Caller caller) =>
        ChangeAddedServer(tool, name, draft, caller, deferCatalog: true);

    internal void ServerResultSent()
    {
        lock (_discoveryGate)
        {
            _pendingServerResults--;
            if (_pendingServerResults == 0)
            {
                _ = ReportCatalogCloseAsync(ReplaceCatalogWhenReady());
            }
        }
    }

    private Task ReplaceCatalogWhenReady() => _pendingServerResults == 0
        ? GetStarted(_sharing).ReplaceCatalogAsync(GetStarted(_catalog)) : Task.CompletedTask;

    private ServerChangeResult CheckServerChange(string tool, string name, ServerDraft? draft, bool ai)
    {
        var existing = _addedServers.FirstOrDefault(entry => entry.Server.Name == name);
        if (tool != "add_server" && (existing is null || (ai && existing.AddedBy != "ai")))
        {
            var message = !ai ? $"There is no server called {name} that you or the AI added."
                : existing is not null ? $"{name} was added by this PC's owner. Only servers an AI added can be changed or removed here."
                : $"There is no server called {name} that an AI added.";
            return new(false, [new("name", message)]);
        }

        if (tool == "remove_server")
        {
            return new(true, []);
        }

        var names = GetStarted(_catalog).Names.Concat(GetStarted(_discovery).SharedNames())
            .Concat(["files", "terminal", "servers"])
            .Where(value => tool != "change_server" || value != name).Distinct(StringComparer.Ordinal).ToArray();
        var problems = AddedServerRules.Check(draft!, names, ServerProbe.Current).ToList();
        if (tool == "add_server" && _addedServers.Length >= AddedServerRules.MaximumServers)
        {
            problems.Insert(0, new("name", "You can add up to 20 servers."));
        }

        return new(problems.Count == 0, problems.AsReadOnly());
    }

    private ServerChangeResult ChangeAddedServer(string tool, string name, ServerDraft? draft, Caller? caller, bool deferCatalog)
    {
        lock (_discoveryGate)
        {
            var result = CheckServerChange(tool, name, draft, caller is not null);
            if (!result.Done)
            {
                return result;
            }

            var entries = _addedServers.ToList();
            var index = entries.FindIndex(entry => entry.Server.Name == name);
            if (tool == "remove_server")
            {
                entries.RemoveAt(index);
            }
            else
            {
                var server = CopyServer(AddedServerRules.ToConfiguredServer(draft!));
                if (tool == "add_server")
                {
                    entries.Add(new(server, caller is null ? "owner" : "ai", caller?.DeviceId, caller?.DeviceName, clock.GetUtcNow()));
                }
                else
                {
                    entries[index] = entries[index] with { Server = server };
                }
            }

            var updated = entries.ToArray();
            // Check the complete catalog before committing anything to disk or memory.
            GetStarted(_discovery).CatalogWithAddedServers(updated);
            GetStarted(_addedStore).Write(updated);
            _addedServers = updated;
            var catalog = GetStarted(_discovery).ReplaceAddedServers(updated);
            GetStarted(_activity).AddSecrets(catalog.SecretValues());
            if (deferCatalog)
            {
                _pendingServerResults++;
            }

            UpdateSnapshot(snapshot =>
            {
                _catalog = catalog;
                _discoveryStatus = GetStarted(_discovery).Describe();
                foreach (var old in _unavailable.Keys.Where(server => !ReferenceEquals(catalog.GetConfiguredServer(server.Name), server)).ToArray())
                {
                    _unavailable.Remove(old);
                }

                return DescribeCatalog(snapshot, catalog);
            });
            if (tool != "add_server")
            {
                KeepOnlySharedUnattended(catalog);
            }

            var savedName = draft?.Name ?? name;
            var verb = tool switch { "add_server" => "ADDED", "change_server" => "CHANGED", _ => "REMOVED" };
            if (tool == "add_server")
            {
                Write($"WARNING {savedName} runs with your rights and can reach your local network");
            }

            Write($"SERVER {verb} {savedName} {(caller is null ? "owner" : $"ai {caller.DeviceId}")}");
            if (caller is null)
            {
                GetStarted(_activity).Record(new(clock.GetUtcNow(), "owner", "This PC", "servers", tool, savedName,
                    "allowed", "owner", "ok", 0));
            }

            _ = ReportCatalogCloseAsync(ReplaceCatalogWhenReady());
            return new(true, []);
        }
    }

    internal string ListServersJson()
    {
        lock (_discoveryGate)
        {
            var catalog = GetStarted(_catalog);
            var rows = new List<Dictionary<string, object?>>();
            foreach (var name in catalog.Names)
            {
                var configured = catalog.GetConfiguredServer(name);
                var added = _addedServers.FirstOrDefault(entry => entry.Server.Name == name);
                var origin = added?.AddedBy ?? (configured is null ? "built-in"
                    : settings.Servers.Any(server => server.Name == name) ? "settings" : "found");
                var row = new Dictionary<string, object?>
                {
                    ["name"] = name,
                    ["kind"] = configured is null ? "built-in" : configured.Type == "stdio" ? "program" : "address",
                    ["origin"] = origin,
                    ["device"] = added?.DeviceName,
                    ["state"] = configured is not null && _unavailable.TryGetValue(configured, out var reason)
                        ? $"not available: {reason}" : "shared",
                };
                if (origin == "ai" && configured is not null)
                {
                    row["program"] = configured.Command;
                    row["arguments"] = configured.Args ?? [];
                    row["address"] = configured.Url;
                    row["workingDirectory"] = configured.WorkingDirectory;
                    row["variables"] = configured.Env?.Keys.ToArray() ?? [];
                }

                rows.Add(row);
            }

            return JsonSerializer.Serialize(rows, JsonSerializerOptions.Web);
        }
    }

    private static ServerDraft CopyDraft(ServerDraft draft) => draft with
    {
        Arguments = draft.Arguments?.ToArray(), Environment = draft.Environment?.ToArray(),
    };

    private static ConfiguredServer CopyServer(ConfiguredServer server) => server with
    {
        Args = server.Args?.ToArray(),
        Env = server.Env is { } env ? new Dictionary<string, string>(env, StringComparer.Ordinal) : null,
        Headers = server.Headers is { } headers ? new Dictionary<string, string>(headers, StringComparer.Ordinal) : null,
    };
}
