using System.Text.RegularExpressions;

namespace StoryForge.Operations;

public static partial class OperationsTimeZones
{
    public const string Default = "UTC";

    [GeneratedRegex("^[A-Za-z0-9_+.-]+(/[A-Za-z0-9_+.-]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex IanaShape();

    public static string RequireIana(string? value)
    {
        var zone = value?.Trim();
        if (string.IsNullOrEmpty(zone))
        {
            throw new OperationsValidationException(
                "timeZone is required and must be an IANA time zone name.");
        }

        if (zone.Length > 64
            || zone.Contains(' ', StringComparison.Ordinal)
            || !IanaShape().IsMatch(zone))
        {
            throw new OperationsValidationException(
                "timeZone must be a bounded IANA time zone name, not a Windows time zone id.");
        }

        try
        {
            TimeZoneInfo.FindSystemTimeZoneById(zone);
        }
        catch (Exception exception) when (
            exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            throw new OperationsValidationException(
                $"timeZone '{zone}' is not a known IANA time zone.");
        }

        return zone;
    }

    public static TimeZoneInfo Find(string zoneId)
    {
        var clean = RequireIana(zoneId);
        return TimeZoneInfo.FindSystemTimeZoneById(clean);
    }
}
