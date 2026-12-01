using System.Text.Json;
using Rmb.Host.Servers;
using Rmb.RelayClient;

namespace Rmb.Host.Core;

internal sealed record AddedServerEntry(ConfiguredServer Server, string AddedBy, string? DeviceId,
    string? DeviceName, DateTimeOffset Added);

internal sealed class AddedServerStore(string dataDirectory)
{
    private static readonly JsonSerializerOptions ReadOptions = new(JsonSerializerOptions.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };
    private readonly string _path = Path.Combine(dataDirectory, "added-servers.json");

    public AddedServerEntry[] Read()
    {
        try
        {
            var json = DeviceStorage.Read<JsonElement>(_path);
            var entries = json.Deserialize<AddedServerEntry[]>(ReadOptions)
                ?? throw new JsonException("Expected an array of added servers.");
            var names = new HashSet<string>(StringComparer.Ordinal);
            if (entries.Length > AddedServerRules.MaximumServers || entries.Any(entry => entry is null
                || entry.Server is null || entry.Server.Name is null || !names.Add(entry.Server.Name)
                || entry.AddedBy is not ("owner" or "ai")
                || (entry.AddedBy == "owner" && (entry.DeviceId is not null || entry.DeviceName is not null))
                || (entry.AddedBy == "ai" && (entry.DeviceId is not { Length: 32 } id
                    || !id.All(Uri.IsHexDigit) || entry.DeviceName is null))))
            {
                throw new InvalidDataException($"Invalid added servers in '{_path}'.");
            }

            return entries;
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
            throw new InvalidDataException($"Invalid added servers in '{_path}'.", exception);
        }
    }

    public void Write(AddedServerEntry[] entries) => DeviceStorage.Write(_path, entries);
}
