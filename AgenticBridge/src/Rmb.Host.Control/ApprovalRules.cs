using System.Security.Cryptography;
using System.Text.Json;

namespace Rmb.Host.Control;

/// <summary>What a grant or rule covers: every call of a tool, or the listed top-level commands (M3bF-C1 §2.1).</summary>
public sealed record GrantScope(IReadOnlyList<string> Commands)
{
    public static GrantScope WholeTool { get; } = new([]);

    public bool IsWholeTool => Commands.Count == 0;

    internal bool IsCoveredBy(HashSet<string?> commands) =>
        commands.Contains(null) || (!IsWholeTool && Commands.All(commands.Contains));
}

/// <summary>Works out the scope of a call; null means the call can only be allowed once.</summary>
public interface IGrantScopes
{
    GrantScope? ScopeFor(string server, string tool, IReadOnlyDictionary<string, System.Text.Json.JsonElement>? arguments);
}

/// <summary>An "Always allow" rule; Command null means every call of the tool.</summary>
public sealed record ApprovalRule(string Id, string DeviceId, string DeviceName, string Server, string Tool, string? Command, DateTimeOffset Created);

/// <summary>The owner's lasting rules, saved as JSON (M3bF-C1 §2.1).</summary>
public sealed class ApprovalRuleStore
{
    private const int RuleIdBytes = 6;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerOptions.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    private readonly Lock _gate = new();
    private readonly string _path;
    private readonly TimeProvider _clock;
    private ApprovalRule[] _rules;

    public ApprovalRuleStore(string path, TimeProvider clock)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(clock);
        _path = Path.GetFullPath(path);
        _clock = clock;
        _rules = Load();
    }

    public event Action? Changed;

    public IReadOnlyList<ApprovalRule> List()
    {
        lock (_gate)
        {
            return Array.AsReadOnly(_rules.OrderBy(rule => rule.Created).ThenBy(rule => rule.Id, StringComparer.Ordinal).ToArray());
        }
    }

    public bool Covers(string deviceId, string server, string tool, GrantScope scope)
    {
        if (IsServerChange(server, tool))
        {
            return false;
        }

        lock (_gate)
        {
            return scope.IsCoveredBy(CommandsFor(deviceId, server, tool));
        }
    }

    public IReadOnlyList<ApprovalRule> Add(Caller caller, string server, string tool, GrantScope scope)
    {
        if (IsServerChange(server, tool))
        {
            return [];
        }

        ApprovalRule[] added;
        lock (_gate)
        {
            var covered = CommandsFor(caller.DeviceId, server, tool);
            if (covered.Contains(null))
            {
                return [];
            }

            var missing = scope.IsWholeTool ? new string?[] { null } : scope.Commands.Where(covered.Add).ToArray();
            if (missing.Length == 0)
            {
                return [];
            }

            var created = _clock.GetUtcNow();
            var existingIds = _rules.Select(rule => rule.Id).ToHashSet(StringComparer.Ordinal);
            var newIds = new SortedSet<string>(StringComparer.Ordinal);
            while (newIds.Count < missing.Length)
            {
                var id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(RuleIdBytes));
                if (existingIds.Add(id))
                {
                    newIds.Add(id);
                }
            }

            // The batch shares a timestamp. Assign its random IDs in order to preserve the command order in List().
            added = newIds.Zip(missing, (id, command) =>
                new ApprovalRule(id, caller.DeviceId, caller.DeviceName, server, tool, command, created)).ToArray();
            Save([.. _rules, .. added]);
        }

        Changed?.Invoke();
        return Array.AsReadOnly(added);
    }

    public bool Remove(string id) => RemoveWhere(rule => rule.Id == id) != 0;

    internal static bool IsServerChange(string server, string tool) =>
        server == "servers" && tool is "add_server" or "change_server" or "remove_server";

    public int RemoveDevice(string deviceId) => RemoveWhere(rule => rule.DeviceId == deviceId);

    private HashSet<string?> CommandsFor(string deviceId, string server, string tool) => _rules
        .Where(rule => rule.DeviceId == deviceId && rule.Server == server && rule.Tool == tool)
        .Select(rule => rule.Command).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private int RemoveWhere(Func<ApprovalRule, bool> match)
    {
        int removed;
        lock (_gate)
        {
            var remaining = _rules.Where(rule => !match(rule)).ToArray();
            removed = _rules.Length - remaining.Length;
            if (removed == 0)
            {
                return 0;
            }

            Save(remaining);
        }

        Changed?.Invoke();
        return removed;
    }

    private ApprovalRule[] Load()
    {
        try
        {
            using var file = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var rules = JsonSerializer.Deserialize<ApprovalRule[]>(file, JsonOptions);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            if (rules is null || rules.Any(rule => rule is null || rule.Id.Length != RuleIdBytes * 2
                || !rule.Id.All(character => char.IsAsciiHexDigitLower(character)) || !ids.Add(rule.Id)))
            {
                throw new InvalidDataException($"Invalid approval rules in '{_path}'.");
            }

            return rules;
        }
        catch (FileNotFoundException)
        {
            return [];
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"Invalid approval rules in '{_path}'.", exception);
        }
    }

    private void Save(ApprovalRule[] rules)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporaryPath = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var file = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(file, rules, JsonOptions);
                file.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, _path, overwrite: true);
            _rules = rules;
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }
}
