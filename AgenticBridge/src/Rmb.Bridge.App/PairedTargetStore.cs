using Rmb.RelayClient;

namespace Rmb.Bridge.App;

internal sealed class PairedTargetStore(string directory)
{
    private readonly string _path = PairedTarget.PathIn(directory);
    private readonly string _lockPath = Path.Combine(directory, "targets.lock");

    public PairedTarget[] Read() => DeviceStorage.ReadList<PairedTarget>(_path);

    public async Task AddAsync(PairedTarget target, CancellationToken cancellationToken)
    {
        using var writeLock = await LockWritesAsync(cancellationToken);
        var current = Read();
        if (current.Any(existing => existing.Alias == target.Alias))
        {
            throw new ArgumentException($"The alias '{target.Alias}' is already in use.");
        }

        DeviceStorage.Write(_path, current.Where(existing => existing.Peer.DeviceId != target.Peer.DeviceId)
            .Append(target).ToArray());
    }

    public async Task RemoveAsync(string peerId, CancellationToken cancellationToken)
    {
        using var writeLock = await LockWritesAsync(cancellationToken);
        var current = Read();
        var remaining = current.Where(target => target.Peer.DeviceId != peerId).ToArray();
        if (remaining.Length != current.Length)
        {
            DeviceStorage.Write(_path, remaining);
        }
    }

    internal async Task RenameAsync(string alias, string newAlias, CancellationToken cancellationToken)
    {
        using var writeLock = await LockWritesAsync(cancellationToken);
        var current = Read();
        var index = Array.FindIndex(current, target => target.Alias == alias);
        if (index < 0)
        {
            throw new InvalidOperationException("That PC is no longer paired.");
        }

        if (current.Any(target => target.Alias == newAlias))
        {
            throw new ArgumentException($"The name '{newAlias}' is already in use.");
        }

        current[index] = current[index] with { Alias = newAlias };
        DeviceStorage.Write(_path, current);
    }

    private async Task<FileStream> LockWritesAsync(CancellationToken cancellationToken)
    {
        const int SharingViolation = 32;
        const int LockViolation = 33;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(_lockPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
            }
            catch (IOException exception) when ((exception.HResult & 0xffff) is SharingViolation or LockViolation)
            {
                // A CLI command or the service is publishing an atomic replacement.
                await Task.Delay(TimeSpan.FromMilliseconds(25), cancellationToken);
            }
        }
    }
}
