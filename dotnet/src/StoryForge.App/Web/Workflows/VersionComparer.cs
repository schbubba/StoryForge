using System.Globalization;

namespace StoryForge.App.Web.Workflows;

internal sealed class VersionComparer : IComparer<string>
{
    public static readonly VersionComparer Instance = new();

    public int Compare(string? left, string? right)
    {
        var (leftCore, leftSuffix) = Split(left);
        var (rightCore, rightSuffix) = Split(right);
        var core = leftCore.CompareTo(rightCore);
        if (core != 0)
        {
            return core;
        }

        if (leftSuffix.Length == 0 && rightSuffix.Length == 0)
        {
            return 0;
        }

        if (leftSuffix.Length == 0)
        {
            return 1;
        }

        if (rightSuffix.Length == 0)
        {
            return -1;
        }

        return StringComparer.Ordinal.Compare(leftSuffix, rightSuffix);
    }

    private static (Version Core, string Suffix) Split(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        var dash = text.IndexOf('-');
        var core = dash >= 0 ? text[..dash] : text;
        var suffix = dash >= 0 ? text[(dash + 1)..] : string.Empty;
        var parts = core.Split('.');
        var major = 0;
        var minor = 0;
        var patch = 0;
        if (parts.Length > 0)
        {
            int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out major);
        }

        if (parts.Length > 1)
        {
            int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out minor);
        }

        if (parts.Length > 2)
        {
            int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out patch);
        }

        return (new Version(major, minor, patch), suffix);
    }
}
