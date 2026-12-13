using System.Text;
using System.Text.RegularExpressions;
using Rmb.Host.Servers;

namespace Rmb.Host.Core;

/// <summary>The kind of server the owner or the AI adds (M3f-C1 §2.1).</summary>
public enum ServerKind
{
    Program,
    Address,
}

/// <summary>What the owner typed (or the AI sent) for one added server (M3f-C1 §2.1).</summary>
public sealed record ServerDraft(
    string Name, ServerKind Kind, string? Program = null, IReadOnlyList<string>? Arguments = null, string? Address = null,
    string? WorkingDirectory = null, IReadOnlyList<KeyValuePair<string, string>>? Environment = null);

/// <summary>One problem, for the field it belongs to: "name", "program", "arguments", "address", "folder" or "variables".</summary>
public sealed record ServerProblem(string Field, string Message);

public sealed record ServerChangeResult(bool Done, IReadOnlyList<ServerProblem> Problems);

/// <summary>What the rules need from this PC; tests pass fakes (M3f-C1 §2.1).</summary>
public sealed record ServerProbe(Func<string, bool> FileExists, Func<string, bool> DirectoryExists, Func<string, string?> FindOnPath)
{
    /// <summary>File.Exists, Directory.Exists and a search of PATH with PATHEXT.</summary>
    public static ServerProbe Current { get; } = new(File.Exists, Directory.Exists, FindProgram);

    private static string? FindProgram(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['\\', '/', ':', '\0']) >= 0)
        {
            return null;
        }

        var extensions = (System.Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var entry in (System.Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(';'))
        {
            var directory = entry.Trim().Trim('"');
            if (directory.Length == 0)
            {
                continue;
            }

            var candidate = Path.Combine(directory, name);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            if (!Path.HasExtension(name))
            {
                foreach (var extension in extensions)
                {
                    var extended = candidate + extension;
                    if (File.Exists(extended))
                    {
                        return extended;
                    }
                }
            }
        }

        return null;
    }
}

/// <summary>Rules and messages for added servers (M3f-C1 §2.2).</summary>
public static class AddedServerRules
{
    public const int MaximumServers = 20;

    public static IReadOnlyList<ServerProblem> Check(ServerDraft draft, IReadOnlyCollection<string> namesInUse, ServerProbe probe) =>
        CheckDraft(draft, namesInUse, probe);

    private static IReadOnlyList<ServerProblem> CheckDraft(ServerDraft draft, IReadOnlyCollection<string> namesInUse, ServerProbe? probe)
    {
        var problems = new List<ServerProblem>();
        if (string.IsNullOrWhiteSpace(draft.Name))
        {
            problems.Add(new("name", "Enter a name."));
        }
        else if (!Regex.IsMatch(draft.Name, "\\A[a-z0-9][a-z0-9_-]{0,31}\\z", RegexOptions.CultureInvariant))
        {
            problems.Add(new("name", "Use up to 32 lowercase letters, digits, - and _, starting with a letter or digit."));
        }
        else if (draft.Name is "files" or "terminal" or "servers")
        {
            problems.Add(new("name", "files, terminal and servers are built in. Choose another name."));
        }
        else if (draft.Name == ChatServer.Name)
        {
            problems.Add(new("name", "chat is built in. Choose another name."));
        }
        else if (namesInUse.Contains(draft.Name, StringComparer.Ordinal))
        {
            problems.Add(new("name", $"Another shared server is called {draft.Name}. Choose another name."));
        }

        var program = NormalizeProgram(draft.Program);
        if (draft.Kind == ServerKind.Program)
        {
            if (program.Length == 0)
            {
                problems.Add(new("program", "Choose the program to run."));
            }
            else if (!IsValidProgram(program, probe))
            {
                problems.Add(new("program", "The program wasn't found. Choose it with Browse or enter its full path."));
            }
        }
        else if (!string.IsNullOrEmpty(draft.Program) || draft.Arguments is { Count: > 0 }
            || !string.IsNullOrEmpty(draft.WorkingDirectory) || draft.Environment is { Count: > 0 })
        {
            problems.Add(new("program", "A server at an address has no program, arguments, folder or variables."));
        }

        if (draft.Arguments is { } arguments && (arguments.Count > 100 || arguments.Any(argument => argument.Contains('\0'))))
        {
            problems.Add(new("arguments", "Too many or invalid arguments."));
        }

        if (draft.Kind == ServerKind.Address)
        {
            if (string.IsNullOrWhiteSpace(draft.Address))
            {
                problems.Add(new("address", "Enter the server's address."));
            }
            else if (!Uri.TryCreate(draft.Address, UriKind.Absolute, out var address) || address.Scheme != "http"
                || address.UserInfo.Length != 0 || address.Host.ToLowerInvariant() is not ("localhost" or "127.0.0.1" or "[::1]"))
            {
                problems.Add(new("address", "Only servers on this PC can be shared. Use an address that starts with http://localhost, http://127.0.0.1 or http://[::1]."));
            }
        }

        if (!string.IsNullOrEmpty(draft.WorkingDirectory) && probe is not null && !probe.DirectoryExists(draft.WorkingDirectory))
        {
            problems.Add(new("folder", "That folder doesn't exist."));
        }

        if (draft.Environment is { } variables)
        {
            if (variables.Count > 32)
            {
                problems.Add(new("variables", "Too many variables."));
            }

            if (variables.Any(pair => !Regex.IsMatch(pair.Key, "\\A[A-Za-z_][A-Za-z0-9_]*\\z", RegexOptions.CultureInvariant)))
            {
                problems.Add(new("variables", "Use letters, digits and _ for variable names, not starting with a digit."));
            }

            foreach (var group in variables.GroupBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1))
            {
                problems.Add(new("variables", $"{group.Key} is listed twice."));
            }
        }

        return problems;
    }

    public static ConfiguredServer ToConfiguredServer(ServerDraft draft)
    {
        // Existence is checked by the caller's probe before conversion. Conversion also works for a stored,
        // temporarily unavailable server, and does not depend on the machine doing the conversion.
        var problems = CheckDraft(draft, [], probe: null);
        if (problems.Count != 0)
        {
            throw new ArgumentException(string.Join(" ", problems.Select(problem => problem.Message)), nameof(draft));
        }

        return draft.Kind == ServerKind.Address
            ? new ConfiguredServer(draft.Name, "http", Url: draft.Address)
            : new ConfiguredServer(draft.Name, "stdio", NormalizeProgram(draft.Program),
                draft.Arguments is { Count: > 0 } ? draft.Arguments.ToArray() : null,
                draft.Environment is { Count: > 0 } ? draft.Environment.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal) : null,
                string.IsNullOrEmpty(draft.WorkingDirectory) ? null : draft.WorkingDirectory);
    }

    public static ServerDraft ToDraft(ConfiguredServer server) => server.Type == "http"
        ? new(server.Name, ServerKind.Address, Address: server.Url)
        : new(server.Name, ServerKind.Program, server.Command, server.Args, WorkingDirectory: server.WorkingDirectory,
            Environment: server.Env?.ToArray());

    private static bool IsValidProgram(string program, ServerProbe? probe)
    {
        if (program.Contains('\0'))
        {
            return false;
        }

        if (Path.IsPathRooted(program))
        {
            return probe is null || probe.FileExists(program);
        }

        return program.IndexOfAny(['\\', '/', ':']) < 0 && (probe is null || probe.FindOnPath(program) is not null);
    }

    internal static string NormalizeProgram(string? program)
    {
        var text = program?.Trim() ?? string.Empty;
        return text.Length >= 2 && text[0] == '"' && text[^1] == '"' ? text[1..^1] : text;
    }
}

/// <summary>Windows command-line splitting for the Arguments field (M3f-C1 §2.1).</summary>
public static class CommandLine
{
    public static IReadOnlyList<string> Split(string line)
    {
        var result = new List<string>();
        var index = 0;
        while (index < line.Length)
        {
            while (index < line.Length && line[index] is ' ' or '\t')
            {
                index++;
            }

            if (index == line.Length)
            {
                break;
            }

            var token = new StringBuilder();
            var quoted = false;
            while (index < line.Length && (quoted || line[index] is not (' ' or '\t')))
            {
                var slashes = 0;
                while (index < line.Length && line[index] == '\\')
                {
                    slashes++;
                    index++;
                }

                if (index < line.Length && line[index] == '"')
                {
                    token.Append('\\', slashes / 2);
                    if (slashes % 2 != 0)
                    {
                        token.Append('"');
                    }
                    else if (quoted && index + 1 < line.Length && line[index + 1] == '"')
                    {
                        token.Append('"');
                        index++;
                    }
                    else
                    {
                        quoted = !quoted;
                    }

                    index++;
                }
                else
                {
                    token.Append('\\', slashes);
                    if (index < line.Length && (quoted || line[index] is not (' ' or '\t')))
                    {
                        token.Append(line[index++]);
                    }
                }
            }

            if (quoted)
            {
                throw new FormatException("A quote isn't closed.");
            }

            result.Add(token.ToString());
        }

        return result;
    }

    public static string Join(IEnumerable<string> arguments) => string.Join(" ", arguments.Select(Quote));

    private static string Quote(string argument)
    {
        if (argument.Length != 0 && argument.IndexOfAny([' ', '\t', '"']) < 0)
        {
            return argument;
        }

        var result = new StringBuilder("\"");
        var slashes = 0;
        foreach (var character in argument)
        {
            if (character == '\\')
            {
                slashes++;
                continue;
            }

            result.Append('\\', character == '"' ? slashes * 2 + 1 : slashes);
            result.Append(character);
            slashes = 0;
        }

        return result.Append('\\', slashes * 2).Append('"').ToString();
    }

    public static (string Program, string? Arguments) SplitPastedProgram(string text, Func<string, bool> fileExists)
    {
        text = text.Trim();
        var unquoted = AddedServerRules.NormalizeProgram(text);
        if (fileExists(unquoted))
        {
            return (unquoted, null);
        }

        try
        {
            var parts = Split(text);
            return parts.Count switch
            {
                0 => (string.Empty, null),
                1 => (parts[0], null),
                _ => (parts[0], Join(parts.Skip(1))),
            };
        }
        catch (FormatException)
        {
            return (text, null);
        }
    }
}
