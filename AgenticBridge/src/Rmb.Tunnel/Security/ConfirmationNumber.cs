using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;

namespace Rmb.Tunnel.Security;

/// <summary>Computes the six-digit confirmation number from both device keys.</summary>
public static class ConfirmationNumber
{
    public static string Compute(string publicKeyA, string publicKeyB)
    {
        var keyA = Convert.FromBase64String(publicKeyA);
        var keyB = Convert.FromBase64String(publicKeyB);
        var (lowerKey, higherKey) = keyA.AsSpan().SequenceCompareTo(keyB) <= 0 ? (keyA, keyB) : (keyB, keyA);

        var digest = SHA256.HashData([.. "rmb-confirm-v1:"u8, .. lowerKey, .. higherKey]);
        var number = BinaryPrimitives.ReadUInt64BigEndian(digest) % 1_000_000;
        return number.ToString("D6", CultureInfo.InvariantCulture);
    }
}
