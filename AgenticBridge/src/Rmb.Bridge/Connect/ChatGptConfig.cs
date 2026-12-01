using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Rmb.Bridge.Connect;

internal sealed class ChatGptConfig
{
    private const string Marker = "# rmb: added by Remote MCP Bridge";
    private const string TableHeader = "[mcp_servers.rmb]";
    private const string BasicString = "\"(?:[^\"\\\\\\r\\n]|\\\\.)*\"";
    private const string Key = "[A-Za-z0-9_-]+|'[^'\\r\\n]*'|" + BasicString;
    private const string DottedKey = $"(?:{Key})(?:[ \\t]*\\.[ \\t]*(?:{Key}))*";
    private const string Literal = "(?:'''[^\\r\\n]*?'''|'[^'\\r\\n]*')";
    private static readonly Regex KeyParts = new(Key);
    private static readonly Regex Statement = new(
        $@"\G[ \t]*(?:(?<header>\[{{1,2}})[ \t]*(?<key>{DottedKey})[ \t]*\]{{1,2}}|(?<key>{DottedKey})[ \t]*=[ \t]*)");
    private static readonly Regex Command = new($"\\A(?<value>{Literal}|{BasicString})[ \\t]*(?:#.*)?\\z");
    private static readonly Regex OwnedCommand = new($"\\Acommand = (?<value>{Literal})\\z");
    private static readonly Regex OwnedArgs = new($"\\Aargs = \\['--data-dir', {Literal}\\]\\z");
    private static readonly Regex BasicStringEscape = new(@"\\(?:U[0-9A-Fa-f]{8}|x[0-9A-Fa-f]{2}|e|.)");
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly string _text;
    private readonly string _shimPath;
    private readonly bool _hasBom;
    private readonly (int Start, int End)? _ownedBlock;

    public ChatGptConfig(byte[] content, string shimPath)
    {
        _shimPath = shimPath;
        _hasBom = content.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        _text = Utf8.GetString(content.AsSpan(_hasBom ? Encoding.UTF8.Preamble.Length : 0));

        string?[] table = [];
        var blockCount = 0;
        var blockHasExtraSettings = false;
        (int Start, int End)? ownedBlock = null;
        for (var start = 0; start < _text.Length;)
        {
            var match = Statement.Match(_text, start);
            if (!match.Success)
            {
                start = NextLine(_text, start);
                continue;
            }

            var key = KeyParts.Matches(match.Groups["key"].Value).Select(part => DecodeString(part.Value)).ToArray();
            var valueStart = match.Index + match.Length;
            if (match.Groups["header"].Success)
            {
                table = key;
                if (IsBridgeKey(table) || (table is ["mcp_servers"] && match.Groups["header"].Length == 2))
                {
                    HasEntry = true;
                    blockCount++;
                }

                if (table is ["mcp_servers", "rmb"] && FindOwnedBlock(start) is { } block)
                {
                    ownedBlock = block;
                }

                start = NextLine(_text, valueStart);
                continue;
            }

            if (table is ["mcp_servers", "rmb"] && ownedBlock is { } owned && start >= owned.End)
            {
                blockHasExtraSettings = true;
            }

            start = InspectAssignment([.. table, .. key], valueStart, inline: false);
        }

        _ownedBlock = blockCount == 1 && !blockHasExtraSettings ? ownedBlock : null;
    }

    public bool HasEntry { get; private set; }

    public bool PointsToShim { get; private set; }

    public bool OwnsBlock => _ownedBlock is not null;

    public byte[] AddBlock(string dataDirectory)
    {
        var firstLineEnd = _text.IndexOf('\n');
        var newline = firstLineEnd switch
        {
            < 0 => Environment.NewLine,
            > 0 when _text[firstLineEnd - 1] == '\r' => "\r\n",
            _ => "\n",
        };
        var separator = _text.Length == 0 ? string.Empty : newline;
        var block = string.Join(newline, Marker, TableHeader, $"command = {AsLiteral(_shimPath)}",
            $"args = ['--data-dir', {AsLiteral(dataDirectory)}]", string.Empty);
        return Encode(_text + separator + block);
    }

    public byte[] RemoveBlock()
    {
        var (start, end) = _ownedBlock!.Value;
        return Encode(_text.Remove(start, end - start));
    }

    private (int Start, int End)? FindOwnedBlock(int header)
    {
        var marker = PreviousLine(_text, header);
        var command = NextLine(_text, header);
        var args = NextLine(_text, command);
        var commandMatch = OwnedCommand.Match(Line(_text, command));
        if (header == 0 || Line(_text, marker) != Marker || Line(_text, header) != TableHeader ||
            !PointsToBridge(commandMatch) || !OwnedArgs.IsMatch(Line(_text, args)))
        {
            return null;
        }

        var end = NextLine(_text, args);
        var start = marker > 0 ? marker - 1 : marker;
        if (start > 0 && _text[start - 1] == '\r')
        {
            start--;
        }

        // The append owns one leading line break. Keep it if removing it would join other lines.
        if (end < _text.Length && start > 0 && _text[start - 1] != '\n')
        {
            start = marker;
        }

        return (start, end);
    }

    private bool PointsToBridge(Match match) =>
        match.Success && ConfigFile.SameCommand(_shimPath, DecodeString(match.Groups["value"].Value));

    private int InspectAssignment(string?[] path, int valueStart, bool inline)
    {
        var end = EndOfValue(_text, valueStart, inline);
        if (IsBridgeKey(path) || path is ["mcp_servers"])
        {
            HasEntry = true;
        }

        if (path is ["mcp_servers", "rmb", "command"])
        {
            PointsToShim |= PointsToBridge(Command.Match(_text[valueStart..end].TrimEnd('\r', '\n')));
        }

        if (valueStart < end && _text[valueStart] == '{' && path is ["mcp_servers"] or ["mcp_servers", "rmb"])
        {
            for (var start = valueStart + 1; start < end;)
            {
                var match = Statement.Match(_text, start);
                if (!match.Success || match.Groups["header"].Success)
                {
                    break;
                }

                var key = KeyParts.Matches(match.Groups["key"].Value).Select(part => DecodeString(part.Value));
                var memberEnd = InspectAssignment([.. path, .. key], match.Index + match.Length, inline: true);
                if (memberEnd >= end || _text[memberEnd] != ',')
                {
                    break;
                }

                start = memberEnd + 1;
            }
        }

        return end;
    }

    private byte[] Encode(string text)
    {
        var bytes = Utf8.GetBytes(text);
        return _hasBom ? [.. Encoding.UTF8.Preamble, .. bytes] : bytes;
    }

    private static bool IsBridgeKey(string?[] path) => path is ["mcp_servers", "rmb", ..];

    private static string AsLiteral(string value)
    {
        if (value.Any(character => char.IsControl(character) && character != '\t') || value.Contains("'''", StringComparison.Ordinal))
        {
            throw new IOException("A Bridge path cannot be represented as a TOML literal string.");
        }

        return value.Contains('\'') ? $"'''{value}'''" : $"'{value}'";
    }

    private static string? DecodeString(string value)
    {
        if (value.StartsWith("'''", StringComparison.Ordinal))
        {
            return value[3..^3];
        }

        if (value[0] == '\'')
        {
            return value[1..^1];
        }

        return value[0] == '"' ? JsonSerializer.Deserialize<string>(BasicStringEscape.Replace(value, AsJsonEscape)) : value;
    }

    private static string AsJsonEscape(Match match)
    {
        var value = match.Value;
        switch (value[1])
        {
            case 'e':
                return "\\u001b";
            case 'x':
                return "\\u00" + value[2..];
            case 'U' when value.Length == 10:
                if (!int.TryParse(value.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var codePoint) ||
                    !Rune.IsValid(codePoint))
                {
                    throw new JsonException("Invalid Unicode scalar in the TOML configuration.");
                }

                return string.Concat(char.ConvertFromUtf32(codePoint).Select(character => $"\\u{(int)character:x4}"));
            default:
                return value;
        }
    }

    private static string Line(string text, int start) => text[start..NextLine(text, start)].TrimEnd('\r', '\n');

    private static int NextLine(string text, int start)
    {
        var newline = text.IndexOf('\n', start);
        return newline < 0 ? text.Length : newline + 1;
    }

    private static int PreviousLine(string text, int start) => start > 1 ? text.LastIndexOf('\n', start - 2) + 1 : 0;

    // Ignore table-like text inside quoted strings, arrays, inline tables and comments.
    private static int EndOfValue(string text, int start, bool inline)
    {
        var depth = 0;
        for (var index = start; index < text.Length; index++)
        {
            switch (text[index])
            {
                case '\'':
                case '"':
                    index = EndOfString(text, index);
                    break;
                case '[':
                case '{':
                    depth++;
                    break;
                case ']':
                case '}':
                    if (inline && depth == 0)
                    {
                        return index;
                    }

                    depth--;
                    break;
                case ',' when inline && depth == 0:
                    return index;
                case '#':
                    index = NextLine(text, index) - 1;
                    goto case '\n';
                case '\n':
                    if (depth == 0)
                    {
                        return index + 1;
                    }

                    break;
            }
        }

        if (depth != 0)
        {
            throw new JsonException("Unclosed value in the TOML configuration.");
        }

        return text.Length;
    }

    private static int EndOfString(string text, int start)
    {
        var quote = text[start];
        var multiline = start + 2 < text.Length && text[start + 1] == quote && text[start + 2] == quote;
        for (var index = start + (multiline ? 3 : 1); index < text.Length; index++)
        {
            if (quote == '"' && text[index] == '\\')
            {
                index++;
            }
            else if (text[index] == quote)
            {
                if (!multiline)
                {
                    return index;
                }

                if (index + 2 < text.Length && text[index + 1] == quote && text[index + 2] == quote)
                {
                    while (index + 1 < text.Length && text[index + 1] == quote)
                    {
                        index++;
                    }

                    return index;
                }
            }
        }

        throw new JsonException("Unclosed string in the TOML configuration.");
    }
}
