using System.Globalization;
using System.Text;

namespace StoryForge.App.UpdateCheck;

/// <summary>
/// Semantic version ordering for update checks. Core numeric parts are compared
/// left to right; a release ranks above a prerelease; prerelease identifiers are
/// compared according to SemVer 2.0 rules and build metadata is ignored.
/// </summary>
internal sealed class UpdateVersion : IComparable<UpdateVersion>
{
    private readonly int[] _core;
    private readonly string[] _prerelease;

    private UpdateVersion(int[] core, string[] prerelease)
    {
        _core = core;
        _prerelease = prerelease;
    }

    public static bool TryParse(string? value, out UpdateVersion version)
    {
        version = new UpdateVersion([0], []);
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        if ((text[0] == 'v' || text[0] == 'V')
            && text.Length > 1
            && char.IsDigit(text[1]))
        {
            text = text[1..];
        }

        var plus = text.IndexOf('+');
        if (plus >= 0)
        {
            // Build metadata is ignored for precedence, but it must be valid.
            var buildText = text[(plus + 1)..];
            if (buildText.Length == 0
                || buildText.Split('.').Any(identifier =>
                    identifier.Length == 0
                    || !identifier.All(character =>
                        char.IsAsciiLetterOrDigit(character) || character == '-')))
            {
                return false;
            }

            text = text[..plus];
        }

        var dash = text.IndexOf('-');
        var coreText = dash >= 0 ? text[..dash] : text;
        var prereleaseText = dash >= 0 ? text[(dash + 1)..] : string.Empty;
        var coreParts = coreText.Split('.');
        if (coreParts.Length is < 1 or > 4)
        {
            return false;
        }

        var core = new int[coreParts.Length];
        for (var index = 0; index < coreParts.Length; index++)
        {
            if (coreParts[index].Length == 0
                || !coreParts[index].All(char.IsAsciiDigit)
                || !int.TryParse(
                    coreParts[index],
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out core[index]))
            {
                return false;
            }
        }

        string[] prerelease = [];
        if (dash >= 0)
        {
            if (prereleaseText.Length == 0)
            {
                return false;
            }

            prerelease = prereleaseText.Split('.');
            foreach (var identifier in prerelease)
            {
                if (identifier.Length == 0
                    || !identifier.All(character =>
                        char.IsAsciiLetterOrDigit(character) || character == '-'))
                {
                    return false;
                }
            }
        }

        version = new UpdateVersion(core, prerelease);
        return true;
    }

    public int CompareTo(UpdateVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        var length = Math.Max(_core.Length, other._core.Length);
        for (var index = 0; index < length; index++)
        {
            var left = index < _core.Length ? _core[index] : 0;
            var right = index < other._core.Length ? other._core[index] : 0;
            var compared = left.CompareTo(right);
            if (compared != 0)
            {
                return compared;
            }
        }

        if (_prerelease.Length == 0 && other._prerelease.Length == 0)
        {
            return 0;
        }

        if (_prerelease.Length == 0)
        {
            return 1;
        }

        if (other._prerelease.Length == 0)
        {
            return -1;
        }

        var shared = Math.Min(_prerelease.Length, other._prerelease.Length);
        for (var index = 0; index < shared; index++)
        {
            var compared = CompareIdentifier(_prerelease[index], other._prerelease[index]);
            if (compared != 0)
            {
                return compared;
            }
        }

        return _prerelease.Length.CompareTo(other._prerelease.Length);
    }

    private static int CompareIdentifier(string left, string right)
    {
        var leftNumeric = left.All(char.IsAsciiDigit);
        var rightNumeric = right.All(char.IsAsciiDigit);
        if (leftNumeric && rightNumeric)
        {
            var leftDigits = TrimLeadingZeros(left);
            var rightDigits = TrimLeadingZeros(right);
            if (leftDigits.Length != rightDigits.Length)
            {
                return leftDigits.Length.CompareTo(rightDigits.Length);
            }

            return string.CompareOrdinal(leftDigits, rightDigits);
        }

        if (leftNumeric)
        {
            return -1;
        }

        if (rightNumeric)
        {
            return 1;
        }

        return string.CompareOrdinal(left, right);
    }

    private static string TrimLeadingZeros(string value)
    {
        var first = 0;
        while (first < value.Length - 1 && value[first] == '0')
        {
            first++;
        }

        return first == 0 ? value : value[first..];
    }

    public override string ToString()
    {
        var builder = new StringBuilder(string.Join('.', _core));
        if (_prerelease.Length > 0)
        {
            builder.Append('-').Append(string.Join('.', _prerelease));
        }

        return builder.ToString();
    }
}
