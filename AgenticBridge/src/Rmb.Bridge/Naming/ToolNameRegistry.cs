using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Rmb.Bridge.Naming;

/// <summary>
/// Maps remote tools to exposed names that every AI client accepts (^[a-zA-Z0-9_-]{1,64}$).
/// Rules: 09-m1-interface-contracts.md §3. Contract M1-C2.
/// </summary>
public sealed class ToolNameRegistry
{
    private const int TargetAliasLimit = 8;
    private const int ServerNameLimit = 12;
    private const int ExposedNameLimit = 64;
    private const int MinimumHashSuffixLength = 6;
    private const int MaximumHashSuffixLength = 16;
    private const int HashSuffixLengthIncrement = 2;

    private static readonly Regex InvalidNameCharacters = new("[^a-zA-Z0-9_-]");

    private readonly object _gate = new();
    private readonly IAliasStore _store;
    private readonly Dictionary<RemoteToolAddress, string> _namesByAddress;
    private Dictionary<string, RemoteToolAddress> _addressesByName;

    public ToolNameRegistry(IAliasStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _addressesByName = new Dictionary<string, RemoteToolAddress>(store.Load(), StringComparer.Ordinal);
        _namesByAddress = _addressesByName.ToDictionary(alias => alias.Value, alias => alias.Key);
    }

    public string GetExposedName(RemoteToolAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(address.TargetAlias);
        ArgumentNullException.ThrowIfNull(address.ServerName);
        ArgumentNullException.ThrowIfNull(address.ToolName);

        lock (_gate)
        {
            if (_namesByAddress.TryGetValue(address, out var existingName))
            {
                return existingName;
            }

            var exposedName = GetServerPrefix(address.TargetAlias, address.ServerName)
                + InvalidNameCharacters.Replace(address.ToolName, "_");
            if (exposedName.Length > ExposedNameLimit || _addressesByName.ContainsKey(exposedName))
            {
                exposedName = FindAvailableSuffixedName(address, exposedName);
            }

            var updatedAddresses = new Dictionary<string, RemoteToolAddress>(_addressesByName, StringComparer.Ordinal)
            {
                [exposedName] = address,
            };
            _store.Save(updatedAddresses);
            _addressesByName = updatedAddresses;
            _namesByAddress.Add(address, exposedName);
            return exposedName;
        }
    }

    public bool TryResolve(string exposedName, [NotNullWhen(true)] out RemoteToolAddress? address)
    {
        lock (_gate)
        {
            return _addressesByName.TryGetValue(exposedName, out address);
        }
    }

    internal static string GetTargetPrefix(string targetAlias) =>
        InvalidNameCharacters.Replace(CutToLength(targetAlias, TargetAliasLimit), "_") + "_";

    internal static string GetServerPrefix(string targetAlias, string serverName) =>
        GetTargetPrefix(targetAlias) + InvalidNameCharacters.Replace(CutToLength(serverName, ServerNameLimit), "_") + "_";

    internal static bool IsExposedName(string name) =>
        name.Length is > 0 and <= ExposedNameLimit && !InvalidNameCharacters.IsMatch(name);

    private string FindAvailableSuffixedName(RemoteToolAddress address, string sanitizedName)
    {
        var fullName = $"{address.TargetAlias}_{address.ServerName}_{address.ToolName}";
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(fullName)));
        for (var suffixLength = MinimumHashSuffixLength;
             suffixLength <= MaximumHashSuffixLength;
             suffixLength += HashSuffixLengthIncrement)
        {
            var baseLimit = ExposedNameLimit - 1 - suffixLength;
            var candidate = $"{CutToLength(sanitizedName, baseLimit)}_{hash[..suffixLength]}";
            if (!_addressesByName.ContainsKey(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException($"All hash suffixes are taken for the tool name '{sanitizedName}'.");
    }

    private static string CutToLength(string value, int limit) => value[..Math.Min(value.Length, limit)];
}
