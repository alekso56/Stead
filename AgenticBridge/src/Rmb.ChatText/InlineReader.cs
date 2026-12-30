using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Rmb.ChatText;

/// <summary>Reads the styles, links and pictures within a piece of text into runs and pictures (M3o-C3 §1).</summary>
internal sealed partial class InlineReader(string text, List<object> parts)
{
    private const string Escapable = "\\`*_~[]()#+-.!|<>{}";

    // After an opening sign these start a file pattern or an operator, not a word.
    private const string NeverOpens = ".,;:/\\)]}|=?";

    private readonly Dictionary<int, (int Start, int End, int After)> _code = FindCode(text);
    private readonly HashSet<char> _openEscapes = [];

    public bool Formatted { get; private set; }

    public void Read() => Read(0, text.Length, ChatStyle.None);

    private void Read(int start, int end, ChatStyle style)
    {
        var plain = new StringBuilder();
        for (var index = start; index < end;)
        {
            var next = ReadOne(index, end, style, plain);
            if (next == index)
            {
                plain.Append(text[index++]);
            }
            else
            {
                index = next;
            }
        }

        Flush(plain, style);
    }

    // Returns the index after what was read, or the same index when nothing special starts here.
    private int ReadOne(int index, int end, ChatStyle style, StringBuilder plain)
    {
        // Addresses and paths are copied whole, so their signs never format anything.
        if (IsWordStart(index) && AddressOrPath().Match(text, index, end - index) is { Success: true } address)
        {
            plain.Append(address.Value);
            return index + address.Length;
        }

        switch (text[index])
        {
            case '\\' when IsEscape(index, end):
                plain.Append(text[index + 1]);
                Formatted = true;
                return index + 2;
            case '`':
                if (_code.TryGetValue(index, out var code) && code.After <= end)
                {
                    Flush(plain, style);
                    AddCode(code.Start, code.End, style);
                    return code.After;
                }

                var ticks = RunLength(index, end);
                plain.Append('`', ticks);
                return index + ticks;
            case '!' when index + 1 < end && text[index + 1] == '[':
                return ReadLink(index + 1, end, style, plain, picture: true) is var afterPicture and > 0 ? afterPicture : index;
            case '[' when index == 0 || !char.IsLetterOrDigit(text[index - 1]):
                return ReadLink(index, end, style, plain, picture: false) is var afterLink and > 0 ? afterLink : index;
            case '<' when Autolink().Match(text, index, end - index) is { Success: true } link:
                plain.Append(link.Groups[1].Value);
                Formatted = true;
                return index + link.Length;
            case '*' or '_' or '~':
                return ReadStyle(index, end, style, plain);
            default:
                return index;
        }
    }

    private void AddCode(int start, int end, ChatStyle style)
    {
        var code = text[start..end];
        if (code.Length > 2 && code[0] == ' ' && code[^1] == ' ')
        {
            code = code[1..^1];
        }

        parts.Add(new ChatRun(code, style | ChatStyle.Code));
        Formatted = true;
    }

    private int ReadStyle(int index, int end, ChatStyle style, StringBuilder plain)
    {
        var sign = text[index];
        var length = RunLength(index, end);
        var added = (sign, length) switch
        {
            ('~', 2) => ChatStyle.Strike,
            ('*' or '_', 1) => ChatStyle.Italic,
            ('*' or '_', 2) => ChatStyle.Bold,
            ('*' or '_', 3) => ChatStyle.Bold | ChatStyle.Italic,
            _ => ChatStyle.None,
        };
        var content = index + length;
        if (added != ChatStyle.None && (style & added) == 0 && (index == 0 || !char.IsLetterOrDigit(text[index - 1]))
            && content < end && !char.IsWhiteSpace(text[content]) && !NeverOpens.Contains(text[content])
            && FindClose(sign, length, content + 1, end) is var close and > 0)
        {
            Flush(plain, style);
            Read(content, close, style | added);
            Formatted = true;
            return close + length;
        }

        plain.Append(sign, length);
        return content;
    }

    private int FindClose(char sign, int length, int from, int end)
    {
        for (var index = from; index < end;)
        {
            if (text[index] == '`' && _code.TryGetValue(index, out var code) && code.After <= end)
            {
                index = code.After;
                continue;
            }

            if (text[index] != sign)
            {
                index++;
                continue;
            }

            var found = RunLength(index, end);
            // Three signs can close an inner and an outer style together.
            if ((found == length || (found == 3 && length < 3 && sign != '~')) && !char.IsWhiteSpace(text[index - 1])
                && text[index - 1] != '\\' && EndsWord(index + found, sign))
            {
                return index + found - length;
            }

            index += found;
        }

        return 0;
    }

    private bool EndsWord(int after, char sign)
    {
        if (after >= text.Length)
        {
            return true;
        }

        // Names such as __init__.py keep their underscores.
        return !char.IsLetterOrDigit(text[after])
            && (sign != '_' || char.IsWhiteSpace(text[after]) || after + 1 >= text.Length || !char.IsLetterOrDigit(text[after + 1]));
    }

    // Returns the index after the link or picture, or 0 when this isn't one.
    private int ReadLink(int open, int end, ChatStyle style, StringBuilder plain, bool picture)
    {
        var close = FindPair(open, end, '[', ']');
        if (close == 0 || close + 1 >= end || text[close + 1] != '(' || FindPair(close + 1, end, '(', ')') is not (var last and > 0))
        {
            return 0;
        }

        var address = Visible(LinkTitle().Replace(text[(close + 2)..last].Trim(), string.Empty).Trim());
        if (address.StartsWith('<') && address.EndsWith('>'))
        {
            address = address[1..^1];
        }

        if (address.Length == 0)
        {
            return 0;
        }

        Formatted = true;
        if (picture)
        {
            AddPicture(Visible(text[(open + 1)..close]).Trim(), address, style, plain);
            return last + 1;
        }

        Flush(plain, style);
        var before = parts.Count;
        Read(open + 1, close, style);
        var label = string.Concat(parts.Skip(before).OfType<ChatRun>().Select(run => run.Text)).Trim();
        if (label == address)
        {
            return last + 1;
        }

        // The address always shows, so the words can't disguise where it leads.
        plain.Append(parts.Count == before || label.Length == 0 ? address : $" ({address})");
        return last + 1;
    }

    private void AddPicture(string description, string address, ChatStyle style, StringBuilder plain)
    {
        if (DrivePath().IsMatch(address))
        {
            Flush(plain, style);
            parts.Add(new ChatPicture(address, description));
        }
        else
        {
            plain.Append("Picture not loaded: ").Append(description).Append(description.Length == 0 ? string.Empty : " ").Append($"({address})");
        }
    }

    private int FindPair(int open, int end, char opening, char closing)
    {
        var depth = 0;
        for (var index = open; index < end; index++)
        {
            if (text[index] == '\n' && opening == '(')
            {
                return 0;
            }

            if (text[index] == opening)
            {
                depth++;
            }
            else if (text[index] == closing && --depth == 0)
            {
                return index;
            }
        }

        return 0;
    }

    private bool IsEscape(int index, int end)
    {
        if (index + 1 >= end || !Escapable.Contains(text[index + 1]))
        {
            return false;
        }

        var sign = text[index + 1];
        if (IsWordStart(index))
        {
            _openEscapes.Add(sign);
            return true;
        }

        // At the end of a word only to close one: in src\* the backslash belongs to a path.
        return _openEscapes.Contains(sign) && (index + 2 >= text.Length || !char.IsLetterOrDigit(text[index + 2]));
    }

    private bool IsWordStart(int index) => index == 0 || char.IsWhiteSpace(text[index - 1]) || text[index - 1] is '(' or '"' or '\'';

    private int RunLength(int index, int end)
    {
        var length = 1;
        while (index + length < end && text[index + length] == text[index])
        {
            length++;
        }

        return length;
    }

    private void Flush(StringBuilder plain, ChatStyle style)
    {
        if (plain.Length > 0)
        {
            parts.Add(new ChatRun(plain.ToString(), style));
            plain.Clear();
        }
    }

    // Marks that change the reading direction or take no space could disguise an address.
    private static string Visible(string value) => string.Concat(value.Where(character =>
        char.GetUnicodeCategory(character) is not (UnicodeCategory.Format or UnicodeCategory.Control)));

    private static Dictionary<int, (int Start, int End, int After)> FindCode(string text)
    {
        var runs = Ticks().Matches(text);
        var next = new Dictionary<int, Match>();
        var closers = new Match?[runs.Count];
        for (var index = runs.Count - 1; index >= 0; index--)
        {
            closers[index] = next.GetValueOrDefault(runs[index].Length);
            next[runs[index].Length] = runs[index];
        }

        var code = new Dictionary<int, (int, int, int)>();
        var after = 0;
        for (var index = 0; index < runs.Count; index++)
        {
            if (runs[index].Index >= after && closers[index] is { } closer)
            {
                after = closer.Index + closer.Length;
                code.Add(runs[index].Index, (runs[index].Index + runs[index].Length, closer.Index, after));
            }
        }

        return code;
    }

    [GeneratedRegex("`+")]
    private static partial Regex Ticks();

    [GeneratedRegex(@"\G(?:https?://|[A-Za-z]:\\|\\\\)\S*")]
    private static partial Regex AddressOrPath();

    [GeneratedRegex(@"\G<(https?://[^\s<>]+)>")]
    private static partial Regex Autolink();

    [GeneratedRegex("""[ \t]+(?:"[^"]*"|'[^']*')$""")]
    private static partial Regex LinkTitle();

    [GeneratedRegex(@"^[A-Za-z]:[\\/].")]
    private static partial Regex DrivePath();
}
