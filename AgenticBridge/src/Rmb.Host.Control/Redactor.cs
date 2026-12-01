using System.Text;
using System.Text.RegularExpressions;

namespace Rmb.Host.Control;

/// <summary>Removes secrets from text before it is logged (M2b-C2 §1.4).</summary>
public static partial class Redactor
{
    internal const int MinimumSecretLength = 4;
    private const string Replacement = "[redacted]";
    private const string SecretNames =
        "password|passwd|pwd|secret|token|apikey|api_key|api-key|authorization|bearer|access_key|client_secret";
    private const string EscapedQuote = """\\(?:"|u002[27])""";

    public static string Redact(string text, IEnumerable<string> knownSecrets)
    {
        var ranges = new List<(int Start, int End)>();

        foreach (var secret in knownSecrets)
        {
            if (secret.Length < MinimumSecretLength)
            {
                continue;
            }

            for (var start = text.IndexOf(secret, StringComparison.Ordinal);
                 start >= 0;
                 start = text.IndexOf(secret, start + 1, StringComparison.Ordinal))
            {
                ranges.Add((start, start + secret.Length));
            }
        }

        AddMatches(JsonSecretValue(), "value");
        AddMatches(NamedSecretValue(), "value");
        AddMatches(RecognizedToken(), "0");
        AddMatches(LongToken(), "0");

        if (ranges.Count == 0)
        {
            return text;
        }

        // Find matches in the original text so one redaction cannot hide another.
        ranges.Sort(static (left, right) => left.Start.CompareTo(right.Start));
        var output = new StringBuilder(text.Length);
        var position = 0;
        foreach (var (start, end) in ranges)
        {
            if (start >= position)
            {
                output.Append(text.AsSpan(position, start - position)).Append(Replacement);
            }

            position = Math.Max(position, end);
        }

        return output.Append(text.AsSpan(position)).ToString();

        void AddMatches(Regex pattern, string group)
        {
            foreach (Match match in pattern.Matches(text))
            {
                var value = match.Groups[group];
                ranges.Add((value.Index, value.Index + value.Length));
            }
        }
    }

    [GeneratedRegex("\"(?:" + SecretNames + """)"\s*:\s*(?:"(?<value>(?:\\.|[^"\\])+)"|(?<value>[^\s,"}\[{]+))""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex JsonSecretValue();

    // Names can be glued to other text. Inside values, consume escaped backslashes in pairs
    // so a literal backslash cannot introduce a quote delimiter.
    [GeneratedRegex(
        """(?:(?:""" + SecretNames + """)\s*[:=]\s*|bearer\s+)(?:["']|""" + EscapedQuote + """)?""" +
        """(?=(?<value>(?>\\\\|(?!""" + EscapedQuote + """)[^\s,"'}])+))""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NamedSecretValue();

    [GeneratedRegex(@"(?:gh[pos]_|github_pat_|sk-|xox[bp]-)[A-Za-z0-9_-]{16,}|AKIA[A-Z0-9]{16}")]
    private static partial Regex RecognizedToken();

    [GeneratedRegex(@"[A-Za-z0-9+/_-]{40,}={0,2}|[A-Fa-f0-9]{32,}")]
    private static partial Regex LongToken();
}
