using System.Text;
using System.Text.RegularExpressions;

namespace Rmb.ChatText;

/// <summary>Reads the simple Markdown of an AI's chat message (M3o-C3 §1).</summary>
public static partial class ChatMarkdown
{
    public const int MaxPictures = 4;

    private const int MaxListLevel = 3;
    private const int SmallestHeading = 3;

    /// <summary>Null when the text has no Markdown, so it is shown exactly as written.</summary>
    public static IReadOnlyList<ChatBlock>? Parse(string text)
    {
        var reader = new Reader(WithoutDirectionMarks(text).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'));
        reader.Read();
        return reader.Formatted ? reader.Blocks.AsReadOnly() : null;
    }

    /// <summary>One line without the signs, for notifications.</summary>
    public static string ToPlainText(string text)
    {
        var plain = Parse(text) is { } blocks ? string.Join(' ', blocks.Select(BlockText)) : text;
        return Whitespace().Replace(plain, " ").Trim();
    }

    /// <summary>Without the invisible marks that turn the text after them around, such as an address or RemoteHelp's own words.</summary>
    public static string WithoutDirectionMarks(string text) => DirectionMarks().Replace(text, string.Empty);

    private static string BlockText(ChatBlock block) => block switch
    {
        ChatParagraph paragraph => RunText(paragraph.Runs),
        ChatHeading heading => RunText(heading.Runs),
        ChatListItem item => RunText(item.Runs),
        ChatQuote quote => RunText(quote.Runs),
        ChatCode code => code.Text,
        ChatPicture picture => PictureText(picture),
        _ => string.Empty,
    };

    private static string RunText(IEnumerable<ChatRun> runs) => string.Concat(runs.Select(run => run.Text));

    private static string PictureText(ChatPicture picture) =>
        $"Picture: {(picture.Description.Length == 0 ? picture.Path : picture.Description)}";

    [GeneratedRegex(@"[\u202A-\u202E\u2066-\u2069]")]
    private static partial Regex DirectionMarks();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"^ {0,3}(#{1,6})[ \t]+(.*?)(?:[ \t]+#+)?[ \t]*$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^ {0,3}(?:-[ \t]*){3,}$|^ {0,3}(?:\*[ \t]*){3,}$|^ {0,3}(?:_[ \t]*){3,}$")]
    private static partial Regex Rule();

    [GeneratedRegex(@"^ {0,3}>[ \t]?(.*)$")]
    private static partial Regex Quote();

    [GeneratedRegex(@"^([ \t]*)([-*+]|(\d{1,9})[.)])[ \t]+(\S.*)$")]
    private static partial Regex ListItem();

    [GeneratedRegex(@"^ {0,3}(`{3,}|~{3,})([^`]*)$")]
    private static partial Regex Fence();

    [GeneratedRegex(@"^[ \t]*\|?[ \t]*:?-+:?[ \t]*(?:\|[ \t]*:?-+:?[ \t]*)+\|?[ \t]*$")]
    private static partial Regex TableRule();

    private sealed class Reader(string[] lines)
    {
        private readonly List<string> _paragraph = [];
        private readonly List<int> _indents = [];
        private int _pictures;

        public List<ChatBlock> Blocks { get; } = [];

        public bool Formatted { get; private set; }

        public void Read()
        {
            for (var index = 0; index < lines.Length;)
            {
                index = ReadBlock(index);
            }

            EndParagraph();
        }

        // Returns the next line to read.
        private int ReadBlock(int index)
        {
            var line = lines[index];
            if (string.IsNullOrWhiteSpace(line))
            {
                EndParagraph();
                return index + 1;
            }

            if (Fence().Match(line) is { Success: true } fence)
            {
                return ReadCode(index + 1, fence.Groups[1].Value);
            }

            if (Heading().Match(line) is { Success: true } heading && heading.Groups[2].Length > 0)
            {
                StartBlock();
                AddText(heading.Groups[2].Value, runs => new ChatHeading(Math.Min(heading.Groups[1].Length, SmallestHeading), runs));
                return index + 1;
            }

            if (Rule().IsMatch(line))
            {
                StartBlock();
                Blocks.Add(new ChatRule());
                return index + 1;
            }

            if (Quote().Match(line) is { Success: true })
            {
                return ReadQuote(index);
            }

            if (line.Contains('|') && index + 1 < lines.Length && TableRule().IsMatch(lines[index + 1]))
            {
                return ReadTable(index);
            }

            // A number other than 1 in the middle of a paragraph is an ordinary sentence.
            if (ListItem().Match(line) is { Success: true } item
                && (_paragraph.Count == 0 || !item.Groups[3].Success || item.Groups[3].Value == "1"))
            {
                return ReadListItem(index, item);
            }

            _indents.Clear();
            _paragraph.Add(line);
            return index + 1;
        }

        private void StartBlock(bool keepList = false)
        {
            EndParagraph();
            Formatted = true;
            if (!keepList)
            {
                _indents.Clear();
            }
        }

        private void EndParagraph()
        {
            if (_paragraph.Count > 0)
            {
                var text = string.Join('\n', _paragraph);
                _paragraph.Clear();
                AddText(text, runs => new ChatParagraph(runs));
            }
        }

        private int ReadCode(int index, string fence)
        {
            StartBlock();
            var code = new List<string>();
            for (; index < lines.Length; index++)
            {
                var line = lines[index].Trim();
                if (line.Length >= fence.Length && line.All(character => character == fence[0]))
                {
                    index++;
                    break;
                }

                code.Add(lines[index]);
            }

            Blocks.Add(new ChatCode(string.Join('\n', code)));
            return index;
        }

        private int ReadQuote(int index)
        {
            StartBlock();
            var quoted = new List<string>();
            while (index < lines.Length && Quote().Match(lines[index]) is { Success: true } quote)
            {
                quoted.Add(quote.Groups[1].Value);
                index++;
            }

            AddText(string.Join('\n', quoted), runs => new ChatQuote(runs));
            return index;
        }

        private int ReadListItem(int index, Match item)
        {
            StartBlock(keepList: true);
            var indent = item.Groups[1].Value.Replace("\t", "    ").Length;
            while (_indents.Count > 0 && indent < _indents[^1])
            {
                _indents.RemoveAt(_indents.Count - 1);
            }

            if (_indents.Count == 0 || indent >= _indents[^1] + 2)
            {
                _indents.Add(indent);
            }

            var level = Math.Min(_indents.Count - 1, MaxListLevel);
            var marker = item.Groups[3].Success ? $"{item.Groups[3].Value}." : "•";
            var text = item.Groups[4].Value;
            index++;
            // An indented line that starts nothing new continues the item.
            while (index < lines.Length && lines[index].StartsWith("  ", StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(lines[index]) && !ListItem().IsMatch(lines[index]) && !Fence().IsMatch(lines[index].Trim()))
            {
                text += "\n" + lines[index++].Trim();
            }

            AddText(text, runs => new ChatListItem(level, marker, runs));
            return index;
        }

        private int ReadTable(int index)
        {
            StartBlock();
            var rows = new List<string[]> { Cells(lines[index]) };
            index += 2;
            while (index < lines.Length && lines[index].Contains('|') && !string.IsNullOrWhiteSpace(lines[index]))
            {
                rows.Add(Cells(lines[index++]));
            }

            var widths = Enumerable.Range(0, rows.Max(row => row.Length))
                .Select(column => rows.Max(row => column < row.Length ? row[column].Length : 0)).ToArray();
            rows.Insert(1, widths.Select(width => new string('─', width)).ToArray());
            Blocks.Add(new ChatCode(string.Join('\n', rows.Select(row =>
                string.Join("  ", row.Select((cell, column) => cell.PadRight(widths[column]))).TrimEnd()))));
            return index;
        }

        private static string[] Cells(string line)
        {
            line = line.Trim();
            line = line.StartsWith('|') ? line[1..] : line;
            line = line.EndsWith('|') && !line.EndsWith("\\|", StringComparison.Ordinal) ? line[..^1] : line;
            return Regex.Split(line, @"(?<!\\)\|").Select(cell =>
            {
                var parts = new List<object>();
                new InlineReader(cell.Replace("\\|", "|").Trim(), parts).Read();
                return string.Concat(parts.Select(part => part is ChatRun run ? run.Text : PictureText((ChatPicture)part)));
            }).ToArray();
        }

        // Pictures become blocks of their own, so the text around them is split.
        private void AddText(string text, Func<IReadOnlyList<ChatRun>, ChatBlock> create)
        {
            var parts = new List<object>();
            var inline = new InlineReader(text, parts);
            inline.Read();
            Formatted |= inline.Formatted;
            var runs = new List<ChatRun>();
            foreach (var part in parts)
            {
                if (part is ChatRun run)
                {
                    runs.Add(run);
                }
                else if (part is ChatPicture picture && ++_pictures > MaxPictures)
                {
                    runs.Add(new ChatRun($"Picture not shown (at most {MaxPictures} a message): {picture.Path}"));
                }
                else
                {
                    AddRuns();
                    Blocks.Add((ChatPicture)part);
                }
            }

            AddRuns();

            void AddRuns()
            {
                if (Merge(runs) is { Count: > 0 } merged)
                {
                    Blocks.Add(create(merged));
                    create = rest => new ChatParagraph(rest);
                }

                runs.Clear();
            }
        }

        private static IReadOnlyList<ChatRun> Merge(List<ChatRun> runs)
        {
            var merged = new List<ChatRun>();
            foreach (var run in runs.Where(run => run.Text.Length > 0))
            {
                if (merged.Count > 0 && merged[^1].Style == run.Style)
                {
                    merged[^1] = merged[^1] with { Text = merged[^1].Text + run.Text };
                }
                else
                {
                    merged.Add(run);
                }
            }

            // Only spaces at the outer edges go; code keeps its own.
            Trim(0, text => text.TrimStart());
            Trim(^1, text => text.TrimEnd());
            return merged.AsReadOnly();

            void Trim(Index at, Func<string, string> trim)
            {
                while (merged.Count > 0 && !merged[at].Style.HasFlag(ChatStyle.Code))
                {
                    var text = trim(merged[at].Text);
                    if (text.Length > 0)
                    {
                        merged[at] = merged[at] with { Text = text };
                        return;
                    }

                    merged.RemoveAt(at.GetOffset(merged.Count));
                }
            }
        }
    }
}
