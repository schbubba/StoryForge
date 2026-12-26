using System.Text.Json;
using StoryForge.Calendar;

namespace StoryForge.App.Web.Calendar;

/// <summary>
/// Closed first-release feed field selection. Title is always published;
/// description, location and reminders are explicit opt-ins. Meeting URLs,
/// attendees, private events and operational overlays are never selectable.
/// </summary>
internal static class CalendarFeedFields
{
    private static readonly string[] Ordered = ["title", "description", "location", "reminders"];
    private static readonly IReadOnlySet<string> Allowed =
        new HashSet<string>(Ordered, StringComparer.Ordinal);

    public static readonly IReadOnlyList<string> Defaults = ["title"];

    public static IReadOnlyList<string> Normalize(IEnumerable<string>? values)
    {
        var supplied = values?.ToArray() ?? [];
        if (supplied.Length == 0)
        {
            throw new CalendarValidationException("fields must include title.");
        }

        var selected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in supplied)
        {
            var field = (raw ?? string.Empty).Trim().ToLowerInvariant();
            if (!Allowed.Contains(field))
            {
                throw new CalendarValidationException(
                    "fields may contain only title, description, location and reminders.");
            }

            if (!selected.Add(field))
            {
                throw new CalendarValidationException("fields must not contain duplicates.");
            }
        }

        if (!selected.Contains("title"))
        {
            throw new CalendarValidationException("fields must include title.");
        }

        return Ordered.Where(selected.Contains).ToArray();
    }

    public static string Serialize(IReadOnlyList<string> fields) =>
        JsonSerializer.Serialize(Normalize(fields));

    public static IReadOnlyList<string> ParseStored(string json)
    {
        try
        {
            var values = JsonSerializer.Deserialize<string[]>(json) ?? [];
            return Normalize(values);
        }
        catch (JsonException)
        {
            throw new CalendarValidationException("Feed fields are not valid JSON.");
        }
    }

    public static bool Expands(IReadOnlyList<string> current, IReadOnlyList<string> next) =>
        next.Any(field => !current.Contains(field, StringComparer.Ordinal));
}
