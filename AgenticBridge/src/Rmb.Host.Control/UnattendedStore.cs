using System.Runtime.ExceptionServices;
using System.Text.Json;

namespace Rmb.Host.Control;

/// <summary>"Keep it on until I turn it off": the devices and servers it covers (M3n-C1 §1, DEV-021, S20).</summary>
public sealed record UnattendedMode(IReadOnlyList<string> Devices, IReadOnlyList<string> Servers);

/// <summary>Keeps "Run commands without asking" on for a PC nobody sits at, saved as JSON (M3n-C1 §1).</summary>
public sealed class UnattendedStore
{
    private const int DeviceIdLength = 32;

    // These come with the mode, so they are never among the servers the owner chose.
    private static readonly string[] AlwaysCovered = ["terminal", "servers"];

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerOptions.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    private readonly Lock _gate = new();
    private readonly string _path;
    private UnattendedMode? _current;

    public UnattendedStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
        try
        {
            using var file = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var saved = JsonSerializer.Deserialize<UnattendedMode>(file, JsonOptions);
            // The JSON options don't check the lists' elements.
            if (saved is null || saved.Devices.Any(id => !IsDeviceId(id)) || saved.Servers.Any(string.IsNullOrEmpty))
            {
                WasDamaged = true;
                return;
            }

            _current = Create(saved.Devices, saved.Servers);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            // It has never been turned on, or it was turned off.
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            // Asking the owner is the safe state.
            WasDamaged = true;
        }
    }

    /// <summary>Raised after each change, outside the lock.</summary>
    public event Action? Changed;

    /// <summary>Null while it is off, also when the file is missing or damaged.</summary>
    public UnattendedMode? Current => Volatile.Read(ref _current);

    /// <summary>The file existed but couldn't be used, so the mode is off.</summary>
    public bool WasDamaged { get; }

    /// <summary>Terminal and the AI's server changes are always covered; other servers only when chosen.</summary>
    public bool Covers(string deviceId, string server) => Current is { } mode
        && mode.Devices.Contains(deviceId, StringComparer.Ordinal)
        && (AlwaysCovered.Contains(server, StringComparer.Ordinal) || mode.Servers.Contains(server, StringComparer.Ordinal));

    /// <summary>Already on: keeps the devices and replaces the servers. Off: covers the given devices (K2).</summary>
    public void TurnOn(IEnumerable<string> pairedDevices, IEnumerable<string> servers)
    {
        var devices = pairedDevices.ToArray();
        foreach (var device in devices)
        {
            RequireDeviceId(device);
        }

        var chosen = servers.ToArray();
        Update(mode => Create(mode?.Devices ?? devices, chosen));
    }

    public void Include(string deviceId)
    {
        RequireDeviceId(deviceId);
        Update(mode => mode is null ? null : Create([.. mode.Devices, deviceId], mode.Servers));
    }

    public void RemoveDevice(string deviceId) =>
        Update(mode => mode is null ? null : Create(mode.Devices.Where(id => id != deviceId), mode.Servers));

    /// <summary>Takes out the servers that are no longer shared, so a new one of the same name asks.</summary>
    public void KeepOnlyServers(IReadOnlyCollection<string> shared) =>
        Update(mode => mode is null ? null : Create(mode.Devices, mode.Servers.Where(name => shared.Contains(name, StringComparer.Ordinal))));

    public void TurnOff()
    {
        ExceptionDispatchInfo? failure = null;
        lock (_gate)
        {
            if (_current is null)
            {
                return;
            }

            // Stopping must work even when the file can't be removed.
            Volatile.Write(ref _current, null);
            try
            {
                File.Delete(_path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
            }
        }

        Changed?.Invoke();
        failure?.Throw();
    }

    private void Update(Func<UnattendedMode?, UnattendedMode?> change)
    {
        lock (_gate)
        {
            var updated = change(_current);
            if (updated is null || (_current is { } current && updated.Devices.SequenceEqual(current.Devices)
                && updated.Servers.SequenceEqual(current.Servers)))
            {
                return;
            }

            Write(updated);
            Volatile.Write(ref _current, updated);
        }

        Changed?.Invoke();
    }

    private void Write(UnattendedMode mode)
    {
        var temporaryPath = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var file = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(file, mode, JsonOptions);
                file.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, _path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    private static UnattendedMode Create(IEnumerable<string> devices, IEnumerable<string> servers) => new(
        Array.AsReadOnly(devices.Distinct(StringComparer.Ordinal).ToArray()),
        Array.AsReadOnly(servers.Except(AlwaysCovered, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray()));

    private static void RequireDeviceId(string deviceId)
    {
        if (!IsDeviceId(deviceId))
        {
            throw new ArgumentException("Expected a 32-character lowercase hexadecimal device ID.", nameof(deviceId));
        }
    }

    private static bool IsDeviceId(string? deviceId) =>
        deviceId is { Length: DeviceIdLength } && deviceId.All(char.IsAsciiHexDigitLower);
}
