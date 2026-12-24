using Rmb.Host.Control;

namespace Rmb.Host.Core;

/// <summary>Running without asking: for one connection (M3g), or until the owner turns it off (M3n-C1 §2).</summary>
public sealed partial class HostEngine
{
    private volatile bool _sessionNoAsk;
    private UnattendedStore? _unattended;

    private UnattendedMode? Unattended => _unattended?.Current;

    public bool SetRunWithoutAsking(bool on)
    {
        if (on && !settings.TerminalEnabled)
        {
            return Current.RunWithoutAsking;
        }

        // Going from one mode to the other must not ask in between.
        SetSessionNoAsk(on, "owner");
        TryChangeUnattended(store => store.TurnOff());
        return Current.RunWithoutAsking;
    }

    public bool KeepRunningWithoutAsking(IReadOnlyList<string> servers)
    {
        ArgumentNullException.ThrowIfNull(servers);
        if (!settings.TerminalEnabled)
        {
            return false;
        }

        var paired = Current.PairedDevices.Select(device => device.DeviceId);
        if (!TryChangeUnattended(store => store.TurnOn(paired, servers)))
        {
            return false;
        }

        SetSessionNoAsk(false, "kept");
        return true;
    }

    public void IncludeUnattended(string deviceId)
    {
        if (IsPaired(deviceId))
        {
            TryChangeUnattended(store => store.Include(deviceId));
        }
    }

    private void SetSessionNoAsk(bool on, string reason)
    {
        lock (_snapshotGate)
        {
            if (_sessionNoAsk == on)
            {
                return;
            }

            _sessionNoAsk = on;
            RefreshNoAsk();
            Write(on ? "NO ASK ON" : $"NO ASK OFF {reason}");
        }
    }

    private UnattendedStore OpenUnattended()
    {
        var store = new UnattendedStore(Path.Combine(settings.DataDirectory, "unattended.json"));
        _unattended = store;
        if (store.WasDamaged)
        {
            Report("UNATTENDED PROBLEM the saved state could not be read, so it is off");
        }

        if (!settings.TerminalEnabled)
        {
            TryChangeUnattended(unattended => unattended.TurnOff());
        }
        else if (!settings.FilesWritable && store.Current is { } mode)
        {
            TryChangeUnattended(unattended => unattended.KeepOnlyServers(mode.Servers.Where(name => name != "files").ToArray()));
        }

        store.Changed += RefreshUnattended;
        return store;
    }

    // The saved state may hold a device that was removed while this Host wasn't running.
    private void KeepOnlyPairedUnattended(IReadOnlyList<ConnectedDevice> paired)
    {
        foreach (var deviceId in Unattended?.Devices.Where(id => paired.All(device => device.DeviceId != id)).ToArray() ?? [])
        {
            TryChangeUnattended(store => store.RemoveDevice(deviceId));
        }
    }

    // Only for a server the owner or the AI took out; one that is just missing for a while stays chosen.
    private void KeepOnlySharedUnattended(HostCatalog catalog) => TryChangeUnattended(store =>
        store.KeepOnlyServers(catalog.Names.Concat(GetStarted(_discovery).SharedNames()).ToHashSet(StringComparer.Ordinal)));

    private bool TryChangeUnattended(Action<UnattendedStore> change)
    {
        if (_unattended is not { } store)
        {
            return false;
        }

        try
        {
            change(store);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Report(store.Current is null
                ? $"UNATTENDED PROBLEM it is off, but could come back after a restart: {exception.Message}"
                : $"UNATTENDED PROBLEM the change could not be saved: {exception.Message}");
            return false;
        }
    }

    private void RefreshUnattended()
    {
        RefreshNoAsk();
        if (Unattended is null)
        {
            Write("UNATTENDED OFF");
        }
        else
        {
            WriteUnattended();
        }
    }

    private void WriteUnattended()
    {
        if (Unattended is { } mode)
        {
            Write($"UNATTENDED ON {mode.Devices.Count} {(mode.Servers.Count == 0 ? "-" : string.Join(',', mode.Servers))}");
        }
    }

    private void RefreshNoAsk() => UpdateSnapshot(snapshot => snapshot with
    {
        RunWithoutAsking = _sessionNoAsk || Unattended is not null,
        Unattended = Unattended,
        Shared = WithNoAskState(snapshot.Shared),
    });

    private IReadOnlyList<SharedItem> WithNoAskState(IReadOnlyList<SharedItem> shared)
    {
        if (!settings.TerminalEnabled)
        {
            return shared;
        }

        var description = Unattended is not null ? "On · always runs commands without asking"
            : _sessionNoAsk ? "On · runs commands without asking" : "On";
        return Array.AsReadOnly(shared.Select(item => item.Kind == "terminal" ? item with { Description = description } : item).ToArray());
    }
}
