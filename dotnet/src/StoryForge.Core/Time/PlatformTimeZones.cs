using System.Text.RegularExpressions;

namespace StoryForge.Core.Time;

/// <summary>
/// Shared IANA time zone validation and DST resolution for pure domain modules.
/// The policy is: a nonexistent local time moves forward to the first valid
/// instant at or after the requested wall time; a repeated local time resolves
/// to its first occurrence. No method uses the host operating-system zone
/// unless the caller passes that zone.
/// </summary>
public static partial class PlatformTimeZones
{
    public const string Default = "UTC";

    [GeneratedRegex("^[A-Za-z0-9_+.-]+(/[A-Za-z0-9_+.-]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex IanaShape();

    public static string RequireIana(string? value)
    {
        var zone = value?.Trim();
        if (string.IsNullOrEmpty(zone))
        {
            throw new ArgumentException(
                "timeZone is required and must be an IANA time zone name.",
                nameof(value));
        }

        if (zone.Length > 64
            || zone.Contains(' ', StringComparison.Ordinal)
            || !IanaShape().IsMatch(zone))
        {
            throw new ArgumentException(
                "timeZone must be a bounded IANA time zone name, not a Windows time zone id.",
                nameof(value));
        }

        try
        {
            TimeZoneInfo.FindSystemTimeZoneById(zone);
        }
        catch (Exception exception) when (
            exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            throw new ArgumentException(
                $"timeZone '{zone}' is not a known IANA time zone.",
                nameof(value));
        }

        return zone;
    }

    public static TimeZoneInfo Find(string zoneId)
    {
        ArgumentNullException.ThrowIfNull(zoneId);
        var clean = RequireIana(zoneId);
        return TimeZoneInfo.FindSystemTimeZoneById(clean);
    }

    public static DateTimeOffset ResolveLocal(TimeZoneInfo zone, DateTime local)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var candidate = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(candidate))
        {
            for (var step = 0; step < 24 * 60 && zone.IsInvalidTime(candidate); step++)
            {
                candidate = candidate.AddMinutes(1);
            }
        }

        if (zone.IsAmbiguousTime(candidate))
        {
            var offset = zone.GetAmbiguousTimeOffsets(candidate).Max();
            return new DateTimeOffset(
                    DateTime.SpecifyKind(candidate, DateTimeKind.Unspecified),
                    offset)
                .ToUniversalTime();
        }

        return new DateTimeOffset(
                TimeZoneInfo.ConvertTimeToUtc(
                    DateTime.SpecifyKind(candidate, DateTimeKind.Unspecified),
                    zone))
            .ToUniversalTime();
    }

    public static DateTimeOffset ResolveLocal(
        TimeZoneInfo zone,
        DateOnly date,
        int minutesFromMidnight)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified)
            .AddMinutes(minutesFromMidnight);
        return ResolveLocal(zone, local);
    }
}
