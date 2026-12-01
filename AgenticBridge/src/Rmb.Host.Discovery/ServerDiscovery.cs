using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Rmb.Host.Servers;
using Rmb.RelayClient;

namespace Rmb.Host.Discovery;

/// <summary>A server found in another app's configuration (M3a-C1 §2).</summary>
public sealed record DiscoveredServer(string Id, string Name, IReadOnlyList<string> Sources, ConfiguredServer Server, string? NotShareableReason);

/// <summary>A problem with a configuration file or entry. The reason never holds file content.</summary>
public sealed record DiscoveryProblem(string File, string Reason);

public sealed record DiscoveryResult(IReadOnlyList<DiscoveredServer> Servers, IReadOnlyList<DiscoveryProblem> Problems);

/// <summary>Finds MCP servers configured for other apps (M3a-C1 §2).</summary>
public static partial class ServerDiscovery
{
    private const int MaximumNameLength = 32;
    private const int IdLength = 12;

    public static DiscoveryResult Scan(UserFolders folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        var scan = new DiscoveryScan();
        scan.Read(folders);
        var usedNames = new HashSet<string>(StringComparer.Ordinal) { "files", "terminal", "servers" };
        var servers = new List<DiscoveredServer>();

        foreach (var group in scan.Entries.GroupBy(entry => entry.Server, new ServerIdentityComparer()))
        {
            var first = group.Key;
            var name = GetUniqueName(first.Name, usedNames);
            var sources = group.Select(entry => entry.Source).Distinct(StringComparer.Ordinal).ToArray();
            var reason = first is { Type: "http", Url: { } url } && !IsShareableHttpUrl(url)
                ? "only servers on this PC can be shared"
                : null;
            servers.Add(new DiscoveredServer(GetId(first), name, sources, first with { Name = name }, reason));
        }

        return new DiscoveryResult(servers.ToArray(), scan.Problems.ToArray());
    }

    private static bool IsShareableHttpUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var endpoint) && endpoint.Scheme == Uri.UriSchemeHttp
        && endpoint.Host is "127.0.0.1" or "localhost" or "[::1]" && endpoint.UserInfo.Length == 0;

    private static string GetId(ConfiguredServer server)
    {
        var identity = server.Type == "stdio"
            ? "stdio\n" + server.Command!.ToLowerInvariant() + "\n" + string.Join('\n', server.Args ?? [])
            : "http\n" + server.Url;
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..IdLength];
    }

    private static string GetUniqueName(string entryName, HashSet<string> usedNames)
    {
        var name = InvalidNameCharacter().Replace(entryName.ToLowerInvariant(), "-");
        name = name[..Math.Min(name.Length, MaximumNameLength)].TrimStart('-', '_');
        if (name.Length == 0)
        {
            name = "server";
        }

        var candidate = name;
        for (var number = 2; !usedNames.Add(candidate); number++)
        {
            var suffix = "-" + number.ToString(CultureInfo.InvariantCulture);
            candidate = name[..Math.Min(name.Length, MaximumNameLength - suffix.Length)] + suffix;
        }

        return candidate;
    }

    [GeneratedRegex("[^a-z0-9_-]")]
    private static partial Regex InvalidNameCharacter();

    private sealed class ServerIdentityComparer : IEqualityComparer<ConfiguredServer>
    {
        public bool Equals(ConfiguredServer? first, ConfiguredServer? second)
        {
            if (first is null || second is null || first.Type != second.Type)
            {
                return ReferenceEquals(first, second);
            }

            return first.Type == "stdio"
                ? StringComparer.OrdinalIgnoreCase.Equals(first.Command, second.Command)
                    && (first.Args ?? []).SequenceEqual(second.Args ?? [], StringComparer.Ordinal)
                : StringComparer.Ordinal.Equals(first.Url, second.Url);
        }

        public int GetHashCode(ConfiguredServer server)
        {
            if (server.Type == "http")
            {
                return StringComparer.Ordinal.GetHashCode(server.Url!);
            }

            var hash = new HashCode();
            hash.Add(server.Command, StringComparer.OrdinalIgnoreCase);
            foreach (var argument in server.Args ?? [])
            {
                hash.Add(argument, StringComparer.Ordinal);
            }

            return hash.ToHashCode();
        }
    }
}
