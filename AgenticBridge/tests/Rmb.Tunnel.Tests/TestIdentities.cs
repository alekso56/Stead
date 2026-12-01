using Rmb.RelayClient;

namespace Rmb.Tunnel.Tests;

/// <summary>Device identities in temporary data folders. Deletes their Windows keys and folders afterwards.</summary>
public sealed class TestIdentities : IDisposable
{
    private readonly List<(string Folder, DeviceIdentity Identity)> _created = [];

    public string NewFolder() => Directory.CreateTempSubdirectory("rmb-identity-").FullName;

    public DeviceIdentity Create(string? folder = null)
    {
        folder ??= NewFolder();
        var identity = DeviceIdentity.LoadOrCreate(folder);
        lock (_created)
        {
            _created.Add((folder, identity));
        }

        return identity;
    }

    public void Dispose()
    {
        foreach (var (folder, identity) in _created)
        {
            identity.Dispose();
            DeviceIdentity.Delete(folder);
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
                // Left for the OS temp cleanup.
            }
        }
    }
}
