using System.Text.Json;

namespace Rmb.Host.Core;

/// <summary>Reads drafts at the console and MCP boundaries without losing duplicate variable names.</summary>
public static class ServerDraftJson
{
    public static ServerDraft Read(JsonElement value, bool inferKind = false)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Expected a server object.");
        }

        var program = Text(value, "program");
        var address = Text(value, "address");
        ServerKind kind;
        if (inferKind)
        {
            if (program is not null && address is not null)
            {
                throw new JsonException("Specify either program or address.");
            }

            kind = address is not null ? ServerKind.Address : ServerKind.Program;
        }
        else
        {
            kind = Text(value, "kind") switch
            {
                "program" => ServerKind.Program,
                "address" => ServerKind.Address,
                _ => throw new JsonException("Expected kind program or address."),
            };
        }

        List<string>? arguments = null;
        if (value.TryGetProperty("arguments", out var args) && args.ValueKind != JsonValueKind.Null)
        {
            if (args.ValueKind != JsonValueKind.Array || args.EnumerateArray().Any(argument => argument.ValueKind != JsonValueKind.String))
            {
                throw new JsonException("Expected an array of strings for arguments.");
            }

            arguments = args.EnumerateArray().Select(argument => argument.GetString()!).ToList();
        }

        List<KeyValuePair<string, string>>? environment = null;
        if (value.TryGetProperty("environment", out var variables) && variables.ValueKind != JsonValueKind.Null)
        {
            if (variables.ValueKind != JsonValueKind.Object
                || variables.EnumerateObject().Any(variable => variable.Value.ValueKind != JsonValueKind.String))
            {
                throw new JsonException("Expected an object of strings for environment.");
            }

            environment = variables.EnumerateObject().Select(variable =>
                new KeyValuePair<string, string>(variable.Name, variable.Value.GetString()!)).ToList();
        }

        return new(Text(value, "name") ?? string.Empty, kind, program, arguments, address,
            Text(value, "workingDirectory"), environment);
    }

    private static string? Text(JsonElement value, string name)
    {
        if (!value.TryGetProperty(name, out var property) || property.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return property.ValueKind == JsonValueKind.String ? property.GetString()
            : throw new JsonException($"Expected a string for {name}.");
    }
}
