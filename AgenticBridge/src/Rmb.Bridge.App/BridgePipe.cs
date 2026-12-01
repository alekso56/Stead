using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace Rmb.Bridge.App;

public static class BridgePipe
{
    public static string NameFor(string directory)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("The Bridge's SID-based named pipe requires Windows.");
        }

        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User?.Value ?? throw new InvalidOperationException("The current user has no Windows SID.");
        var path = Path.GetFullPath(directory).ToLowerInvariant();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(path));
        return $"rmb-bridge-{sid}-{Convert.ToHexStringLower(hash.AsSpan(0, 4))}";
    }
}

