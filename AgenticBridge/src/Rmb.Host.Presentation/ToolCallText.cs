using System.Text.Json;
using Rmb.Host.Core;

namespace Rmb.Host.Presentation;

internal static class ToolCallText
{
    internal static string What(string server, string tool) => $"{ServerName(server)} · {Action(server, tool)}";

    internal static string ApprovalAction(string server, string tool) => (server, tool) switch
    {
        ("terminal", "run_command") => Action(server, tool),
        ("files", "write_file" or "create_folder" or "move") => "change a file",
        ("files", "send_image") => Action(server, tool),
        ("servers", "add_server" or "change_server" or "remove_server") => Action(server, tool),
        _ => $"use {tool}",
    };

    internal static string ApprovalWhere(string server, string tool, string? workingDirectory) => (server, tool, workingDirectory) switch
    {
        ("servers", _, _) => "Servers · runs with your rights on this PC",
        ("terminal", "run_command", null) => "Terminal · runs as you, folder not known",
        ("terminal", "run_command", { } directory) => $"Terminal · runs as you in {directory}",
        _ => What(server, tool),
    };

    internal static string Details(string server, string tool, string arguments)
    {
        if (server == "servers")
        {
            return ServerDetails(arguments);
        }

        if ((server, tool) == ("files", "send_image"))
        {
            return SentImageDetails(arguments);
        }

        var argumentName = (server, tool) switch
        {
            ("terminal", "run_command") => "command",
            ("files", "move") => "source",
            ("files", _) => "path",
            _ => null,
        };
        if (argumentName is null)
        {
            return arguments;
        }

        try
        {
            using var document = JsonDocument.Parse(arguments);
            var root = document.RootElement;
            if (ReadString(root, argumentName) is not { } value)
            {
                return arguments;
            }

            return (server, tool) == ("files", "move")
                ? ReadString(root, "destination") is { } destination ? $"{value} → {destination}" : arguments
                : value;
        }
        catch (JsonException)
        {
            // Recorded arguments can be truncated after redaction, leaving only a partial JSON object.
            return arguments;
        }
    }

    internal static string ServerName(string server) => server switch
    {
        "files" => "Files",
        "terminal" => "Terminal",
        "servers" => "Servers",
        _ => server,
    };

    private static string Action(string server, string tool) => (server, tool) switch
    {
        ("servers", "add_server") => "add a server",
        ("servers", "change_server") => "change a server",
        ("servers", "remove_server") => "remove a server",
        ("terminal", "run_command") => "run a command",
        ("files", "read_file") => "read a file",
        ("files", "write_file") => "write a file",
        ("files", "list_folder") => "list a folder",
        ("files", "search_files") => "search files",
        ("files", "file_info") => "look at a file",
        ("files", "create_folder") => "create a folder",
        ("files", "move") => "move or rename",
        ("files", "view_image") => "look at an image",
        ("files", "get_image") => "copy an image",
        ("files", "send_image") => "send an image",
        _ => tool,
    };

    private static string? ReadString(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string SentImageDetails(string arguments)
    {
        try
        {
            using var document = JsonDocument.Parse(arguments);
            var root = document.RootElement;
            if (ReadString(root, "path") is not { } path || ReadString(root, "image") is not { } image)
            {
                return arguments;
            }

            var replaces = root.TryGetProperty("replace", out var replace) && replace.ValueKind == JsonValueKind.True;
            return string.Join("\r\n", replaces ? [path, image, "Replaces the file if it exists."] : new[] { path, image });
        }
        catch (JsonException)
        {
            // Recorded arguments can be truncated, leaving only a partial JSON object.
            return arguments;
        }
    }

    private static string ServerDetails(string arguments)
    {
        try
        {
            using var document = JsonDocument.Parse(arguments);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return arguments;
            }

            var lines = new List<string>();
            AddString("name", "Name");
            AddString("program", "Program");
            if (root.TryGetProperty("arguments", out var values) && values.ValueKind == JsonValueKind.Array)
            {
                var items = values.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.String)
                    .Select(value => value.GetString()!).ToArray();
                if (items.Length != 0)
                {
                    lines.Add($"Arguments: {CommandLine.Join(items)}");
                }
            }

            AddString("address", "Address");
            AddString("workingDirectory", "Start in");
            if (root.TryGetProperty("environment", out var environment) && environment.ValueKind == JsonValueKind.Object)
            {
                var variables = environment.EnumerateObject().Select(pair => $"{pair.Name}={pair.Value.GetString()}").ToArray();
                if (variables.Length != 0)
                {
                    lines.Add($"Variables: {string.Join(", ", variables)}");
                }
            }

            return string.Join("\r\n", lines);

            void AddString(string name, string label)
            {
                if (ReadString(root, name) is { Length: > 0 } value)
                {
                    lines.Add($"{label}: {value}");
                }
            }
        }
        catch (JsonException)
        {
            // Activity summaries may contain truncated JSON; retain the available text.
            return arguments;
        }
    }
}
