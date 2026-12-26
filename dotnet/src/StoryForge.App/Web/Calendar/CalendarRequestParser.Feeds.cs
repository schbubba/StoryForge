using System.Text.Json;
using StoryForge.Calendar;

namespace StoryForge.App.Web.Calendar;

internal sealed record FeedCreateInput(
    string CalendarId,
    IReadOnlyList<string> Fields);

internal sealed record FeedUpdateInput(IReadOnlyList<string> Fields);

internal sealed record FeedPreviewInput(
    string CalendarId,
    IReadOnlyList<string> Fields);

internal static partial class CalendarRequestParser
{
    private static readonly IReadOnlySet<string> FeedCreateFields =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "calendarId", "fields",
        };

    private static readonly IReadOnlySet<string> FeedUpdateFields =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "fields",
        };

    public static FeedCreateInput ParseFeedCreate(JsonElement body)
    {
        string? calendarId = null;
        IReadOnlyList<string>? fields = null;
        ForEachField(body, FeedCreateFields, (field, value) =>
        {
            switch (field)
            {
                case "calendarId":
                    calendarId = ReadString(value, field);
                    break;
                case "fields":
                    fields = ParseFeedFields(value);
                    break;
            }
        });
        if (calendarId is null)
        {
            throw Required("calendarId");
        }

        return new FeedCreateInput(calendarId, fields ?? CalendarFeedFields.Defaults);
    }

    public static FeedUpdateInput ParseFeedUpdate(JsonElement body)
    {
        IReadOnlyList<string>? fields = null;
        ForEachField(body, FeedUpdateFields, (field, value) =>
        {
            if (field == "fields")
            {
                fields = ParseFeedFields(value);
            }
        });
        if (fields is null)
        {
            throw Required("fields");
        }

        return new FeedUpdateInput(fields);
    }

    public static FeedPreviewInput ParseFeedPreview(JsonElement body)
    {
        string? calendarId = null;
        IReadOnlyList<string>? fields = null;
        ForEachField(body, FeedCreateFields, (field, value) =>
        {
            switch (field)
            {
                case "calendarId":
                    calendarId = ReadString(value, field);
                    break;
                case "fields":
                    fields = ParseFeedFields(value);
                    break;
            }
        });
        if (calendarId is null)
        {
            throw Required("calendarId");
        }

        return new FeedPreviewInput(calendarId, fields ?? CalendarFeedFields.Defaults);
    }

    private static IReadOnlyList<string> ParseFeedFields(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            throw CalendarRequestException.Validation(
                "fields",
                "fields must be an array of field names.");
        }

        var fields = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                throw CalendarRequestException.Validation(
                    "fields",
                    "fields must contain only strings.");
            }

            fields.Add(item.GetString() ?? string.Empty);
        }

        try
        {
            return CalendarFeedFields.Normalize(fields);
        }
        catch (CalendarValidationException exception)
        {
            throw CalendarRequestException.Validation("fields", exception.Message);
        }
    }
}
