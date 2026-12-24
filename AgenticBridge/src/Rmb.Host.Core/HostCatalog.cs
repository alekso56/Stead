using System.Text.RegularExpressions;
using ModelContextProtocol.Server;
using Rmb.Host.Control;
using Rmb.Host.Core;
using Rmb.Host.Files;
using Rmb.Host.Servers;
using Rmb.Host.Terminal;

namespace Rmb.Host;

internal sealed partial class HostCatalog
{
    private const string Files = "files";
    private const string Terminal = "terminal";
    private const string Servers = "servers";

    private readonly HostSettings _settings;
    private readonly SharedFolders _folders;
    private readonly TerminalOptions _terminalOptions;
    private readonly Dictionary<string, ConfiguredServer> _configuredServers;
    private readonly Dictionary<string, ServerPolicy> _policies;
    private readonly IReadOnlyList<AddedServerEntry> _added;

    public HostCatalog(HostSettings settings, SharedFolders folders, IEnumerable<ConfiguredServer> discoveredServers,
        IReadOnlyList<AddedServerEntry>? added = null)
    {
        _settings = settings;
        _folders = folders;
        ArgumentNullException.ThrowIfNull(settings.Servers);
        _added = added ?? [];
        var addedNames = _added.Select(entry => entry.Server.Name).ToHashSet(StringComparer.Ordinal);
        _configuredServers = ReadConfiguredServers([.. settings.Servers,
            .. discoveredServers.Where(server => !addedNames.Contains(server.Name)), .. _added.Select(entry => entry.Server)]);
        _policies = ReadPolicies(settings.ServerPolicies);
        _terminalOptions = new(settings.TerminalOutputLimitBytes, TimeSpan.FromSeconds(settings.TerminalTimeoutSeconds),
            DefaultWorkingDirectory: settings.DefaultTerminalDirectory());
        Names = [Files, .. settings.TerminalEnabled ? new[] { Terminal } : [],
            .. settings.TerminalEnabled && settings.AiCanAddServers ? new[] { Servers } : [], .. _configuredServers.Keys];
    }

    public IReadOnlyList<string> Names { get; }

    public ConfiguredServer? GetConfiguredServer(string name) => _configuredServers.GetValueOrDefault(name);

    public IEnumerable<string> SecretValues() => _configuredServers.Values.SelectMany(server => server.SecretValues());

    public IReadOnlyList<SharedItem> Describe(IReadOnlyDictionary<ConfiguredServer, string> unavailable,
        IEnumerable<ConfiguredServer> listedInDiscovery)
    {
        var folders = _folders.Roots.Select(root => Path.GetFileName(root) is { Length: > 0 } name ? name : root);
        var access = _settings.FilesWritable ? "read and write" : "read only";
        var files = _folders.Roots.Count == 0 ? "No folders selected" : $"{string.Join(", ", folders)} · {access}";
        var terminal = _settings.TerminalEnabled ? "On" : "Off · when on, asks you before every command";
        var items = new List<SharedItem>
        {
            new(Files, Files, files, null),
            new(Terminal, Terminal, terminal, null),
        };
        var addedServers = _added.Select(entry => entry.Server);
        items.AddRange(_configuredServers.Values.Except<ConfiguredServer>(listedInDiscovery.Concat(addedServers), ReferenceEqualityComparer.Instance)
            .Select(server => new SharedItem(server.Name, "configured",
                server.Type == "http" ? "Local HTTP server" : "Local command", unavailable.GetValueOrDefault(server)) { Origin = "settings" }));
        items.AddRange(_added.Select(entry => new SharedItem(entry.Server.Name, "added", "Shared",
            unavailable.GetValueOrDefault(entry.Server)) { Origin = entry.AddedBy, AddedBy = entry.DeviceName }));
        return items.AsReadOnly();
    }

    public ServerPolicy GetPolicy(string name) => name == Servers ? ServerPolicy.AllowReadOnly
        : _policies.GetValueOrDefault(name, ServerPolicy.AllowReadOnly);

    public McpServerOptions CreateServerOptions(string name, ImageTools images) => name switch
    {
        Files => FilesServer.CreateServerOptions(_folders, _settings.FilesWritable, images),
        Terminal when _settings.TerminalEnabled => TerminalServer.CreateServerOptions(_terminalOptions),
        _ => throw new ArgumentException($"Server '{name}' is not shared.", nameof(name)),
    };

    private static Dictionary<string, ConfiguredServer> ReadConfiguredServers(ConfiguredServer[] servers)
    {
        var configured = new Dictionary<string, ConfiguredServer>(StringComparer.Ordinal);
        for (var index = 0; index < servers.Length; index++)
        {
            var server = servers[index];
            if (server?.Name is not { } name || !ServerNamePattern().IsMatch(name))
            {
                throw new ArgumentException($"Invalid server name '{server?.Name}' at servers[{index}]. "
                    + "Use 1–32 lowercase letters, digits, underscores or hyphens, starting with a letter or digit.");
            }

            if (name is Files or Terminal or Servers || !configured.TryAdd(name, server))
            {
                throw new ArgumentException($"Server name '{name}' is reserved or already configured.");
            }

            switch (server.Type)
            {
                case "stdio":
                    if (server.Url is not null || server.Headers is not null)
                    {
                        throw new ArgumentException($"Server '{name}' uses HTTP settings with type 'stdio'.");
                    }

                    if (server.MemoryLimitMb <= 0)
                    {
                        throw new ArgumentException($"Server '{name}' requires a positive memoryLimitMb.");
                    }

                    break;
                case "http":
                    if (!Uri.TryCreate(server.Url, UriKind.Absolute, out var endpoint) || endpoint.Scheme != Uri.UriSchemeHttp
                        || endpoint.Host is not ("127.0.0.1" or "localhost" or "[::1]") || endpoint.UserInfo.Length != 0)
                    {
                        throw new ArgumentException($"Server '{name}' requires an HTTP URL on 127.0.0.1, localhost or [::1].");
                    }

                    if (server.Command is not null || server.Args is not null || server.Env is not null
                        || server.WorkingDirectory is not null || server.MemoryLimitMb != 1024)
                    {
                        throw new ArgumentException($"Server '{name}' uses stdio settings with type 'http'.");
                    }

                    break;
                default:
                    throw new ArgumentException($"Server '{name}' must have type 'stdio' or 'http'.");
            }

            if (server.Env?.Values.Any(value => value is null) == true || server.Headers?.Values.Any(value => value is null) == true)
            {
                throw new ArgumentException($"Server '{name}' requires string values in its environment and headers.");
            }
        }

        return configured;
    }

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9_-]{0,31}\z")]
    private static partial Regex ServerNamePattern();

    private static Dictionary<string, ServerPolicy> ReadPolicies(Dictionary<string, string>? values)
    {
        var policies = new Dictionary<string, ServerPolicy>(StringComparer.OrdinalIgnoreCase);
        if (values is null)
        {
            return policies;
        }

        foreach (var (name, value) in values)
        {
            if (string.Equals(name, Servers, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var policy = value?.ToUpperInvariant() switch
            {
                "ALLOWREADONLY" => ServerPolicy.AllowReadOnly,
                "ALWAYSASK" => ServerPolicy.AlwaysAsk,
                "ALWAYSALLOW" => ServerPolicy.AlwaysAllow,
                "DENYALL" => ServerPolicy.DenyAll,
                _ => throw new ArgumentException($"Unknown server policy '{value ?? "null"}' for '{name}'."),
            };
            policies.Add(name, policy);
        }

        return policies;
    }
}
