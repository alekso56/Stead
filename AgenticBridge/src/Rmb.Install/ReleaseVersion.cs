using System.Text.RegularExpressions;

namespace Rmb.Install;

/// <summary>Strict SemVer 2 parsing and precedence for release decisions.</summary>
internal sealed partial class ReleaseVersion(string[] core, string[] prerelease) : IComparable<ReleaseVersion>
{
    private readonly string[] _core = core;
    private readonly string[] _prerelease = prerelease;

    internal static bool TryParse(string? value, out ReleaseVersion version)
    {
        version = null!;
        if (value is null)
        {
            return false;
        }

        var match = VersionPattern().Match(value);
        if (!match.Success)
        {
            return false;
        }

        var labels = match.Groups["prerelease"].Value.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (labels.Any(label => label.Length > 1 && label[0] == '0' && IsNumeric(label)))
        {
            return false;
        }

        version = new ReleaseVersion(match.Groups["core"].Value.Split('.'), labels);
        return true;
    }

    public int CompareTo(ReleaseVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        for (var index = 0; index < _core.Length; index++)
        {
            var comparison = CompareNumbers(_core[index], other._core[index]);
            if (comparison != 0)
            {
                return comparison;
            }
        }

        if (_prerelease.Length == 0 || other._prerelease.Length == 0)
        {
            return (_prerelease.Length == 0).CompareTo(other._prerelease.Length == 0);
        }

        for (var index = 0; index < Math.Min(_prerelease.Length, other._prerelease.Length); index++)
        {
            var left = _prerelease[index];
            var right = other._prerelease[index];
            var leftNumeric = IsNumeric(left);
            var rightNumeric = IsNumeric(right);
            var comparison = (leftNumeric, rightNumeric) switch
            {
                (true, true) => CompareNumbers(left, right),
                (false, false) => string.CompareOrdinal(left, right),
                _ => rightNumeric.CompareTo(leftNumeric),
            };
            if (comparison != 0)
            {
                return comparison;
            }
        }

        return _prerelease.Length.CompareTo(other._prerelease.Length);
    }

    private static bool IsNumeric(string label) => label.All(char.IsAsciiDigit);

    private static int CompareNumbers(string left, string right) =>
        left.Length == right.Length ? string.CompareOrdinal(left, right) : left.Length.CompareTo(right.Length);

    [GeneratedRegex("""\A(?<core>(?:0|[1-9][0-9]*)(?:\.(?:0|[1-9][0-9]*)){2})(?:-(?<prerelease>[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z""",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();
}
