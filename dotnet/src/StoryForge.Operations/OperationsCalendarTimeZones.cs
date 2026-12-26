using StoryForge.Core.Time;

namespace StoryForge.Operations;

public static class OperationsTimeZones
{
    public const string Default = PlatformTimeZones.Default;

    public static string RequireIana(string? value)
    {
        try
        {
            return PlatformTimeZones.RequireIana(value);
        }
        catch (ArgumentException exception)
        {
            throw new OperationsValidationException(exception.Message);
        }
    }

    public static TimeZoneInfo Find(string zoneId) =>
        TimeZoneInfo.FindSystemTimeZoneById(RequireIana(zoneId));
}
