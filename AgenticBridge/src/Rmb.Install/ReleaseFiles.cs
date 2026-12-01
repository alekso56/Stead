using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;

[assembly: InternalsVisibleTo("rmb-release")]

namespace Rmb.Install;

internal static class ReleaseFiles
{
    internal const string ManifestName = "release-manifest.json";

    internal static JsonSerializerOptions JsonOptions { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
    };

    internal static bool IsPackageFileName(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        !value.EndsWith('.') && !value.EndsWith(' ') &&
        value.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) < 0 &&
        !value.Any(char.IsControl);

    internal static FileStream OpenVerifiedPackage(string path, ReleaseManifest manifest)
    {
        FileStream? stream = null;
        try
        {
            stream = File.OpenRead(path);
            if (stream.Length != manifest.Size ||
                Convert.ToHexStringLower(SHA256.HashData(stream)) != manifest.Sha256)
            {
                throw PackageMismatch();
            }
            return stream;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            stream?.Dispose();
            throw PackageMismatch();
        }
        catch
        {
            stream?.Dispose();
            throw;
        }
    }

    internal static void WriteAtomically(string path, byte[] bytes)
    {
        var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporaryPath, bytes);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    private static ReleaseVerificationException PackageMismatch() =>
        new("package", "The package does not match the signed release.");
}
