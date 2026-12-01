using System.Text.Json;

namespace Rmb.Bridge.Naming;

/// <summary>Stores the alias table as a JSON file.</summary>
public sealed class JsonFileAliasStore : IAliasStore
{
    private readonly string _filePath;

    public JsonFileAliasStore(string filePath)
    {
        _filePath = Path.GetFullPath(filePath);
    }

    public IReadOnlyDictionary<string, RemoteToolAddress> Load()
    {
        FileStream stream;
        try
        {
            stream = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        }
        catch (FileNotFoundException)
        {
            return new Dictionary<string, RemoteToolAddress>();
        }
        catch (DirectoryNotFoundException)
        {
            return new Dictionary<string, RemoteToolAddress>();
        }

        using (stream)
        {
            var aliases = JsonSerializer.Deserialize<Dictionary<string, RemoteToolAddress>>(stream);
            if (aliases is null || aliases.Values.Any(address =>
                address is null || address.TargetAlias is null || address.ServerName is null || address.ToolName is null))
            {
                throw new JsonException($"The alias table in '{_filePath}' contains invalid data.");
            }

            return aliases;
        }
    }

    public void Save(IReadOnlyDictionary<string, RemoteToolAddress> aliases)
    {
        ArgumentNullException.ThrowIfNull(aliases);
        var directory = Path.GetDirectoryName(_filePath)!;
        Directory.CreateDirectory(directory);

        // Replace the previous table only after writing the complete new one.
        var temporaryPath = Path.Combine(directory, Path.GetRandomFileName());
        var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
            {
                JsonSerializer.Serialize(stream, aliases);
            }

            File.Move(temporaryPath, _filePath, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }
}
