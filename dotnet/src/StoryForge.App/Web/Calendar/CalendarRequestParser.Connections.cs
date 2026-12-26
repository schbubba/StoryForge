using System.Text.Json;
using StoryForge.Calendar;

namespace StoryForge.App.Web.Calendar;

internal sealed record GoogleConnectionStartInput(
    CalendarConnectionOwnerType OwnerType,
    string? ReturnRoute);

internal sealed record ConnectionBindInput(string CalendarId);

internal sealed record ConnectionStatusInput(string Status);

internal sealed record BindingStatusInput(string Status);

internal sealed record ConflictResolveInput(string Resolution);

internal static partial class CalendarRequestParser
{
    private static readonly IReadOnlySet<string> ConnectionStartFields =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "ownerType", "returnRoute",
        };

    private static readonly IReadOnlySet<string> ConnectionBindFields =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "calendarId",
        };

    private static readonly IReadOnlySet<string> StatusFields =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "status",
        };

    private static readonly IReadOnlySet<string> ConflictResolveFields =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "resolution",
        };

    public static GoogleConnectionStartInput ParseGoogleConnectionStart(JsonElement body)
    {
        var ownerType = CalendarConnectionOwnerType.User;
        string? returnRoute = null;
        ForEachField(body, ConnectionStartFields, (field, value) =>
        {
            switch (field)
            {
                case "ownerType":
                    ownerType = ParseOwnerType(ReadString(value, field));
                    break;
                case "returnRoute":
                    returnRoute = ReadString(value, field);
                    break;
            }
        });
        return new GoogleConnectionStartInput(ownerType, returnRoute);
    }

    public static ConnectionBindInput ParseConnectionBind(JsonElement body)
    {
        string? calendarId = null;
        ForEachField(body, ConnectionBindFields, (field, value) =>
        {
            if (field == "calendarId")
            {
                calendarId = ReadString(value, field);
            }
        });
        if (calendarId is null)
        {
            throw Required("calendarId");
        }

        return new ConnectionBindInput(calendarId);
    }

    public static ConnectionStatusInput ParseConnectionStatus(JsonElement body)
    {
        string? status = null;
        ForEachField(body, StatusFields, (field, value) =>
        {
            if (field == "status")
            {
                status = ReadString(value, field).Trim().ToLowerInvariant();
            }
        });
        if (status is null)
        {
            throw Required("status");
        }

        if (status != "disabled")
        {
            throw CalendarRequestException.Validation(
                "status",
                "status must be disabled.");
        }

        return new ConnectionStatusInput(status);
    }

    public static BindingStatusInput ParseBindingStatus(JsonElement body)
    {
        string? status = null;
        ForEachField(body, StatusFields, (field, value) =>
        {
            if (field == "status")
            {
                status = ReadString(value, field).Trim().ToLowerInvariant();
            }
        });
        if (status is null)
        {
            throw Required("status");
        }

        if (status is not ("active" or "paused" or "disabled"))
        {
            throw CalendarRequestException.Validation(
                "status",
                "status must be active, paused or disabled.");
        }

        return new BindingStatusInput(status);
    }

    public static ConflictResolveInput ParseConflictResolve(JsonElement body)
    {
        string? resolution = null;
        ForEachField(body, ConflictResolveFields, (field, value) =>
        {
            if (field == "resolution")
            {
                resolution = ReadString(value, field).Trim().ToLowerInvariant();
            }
        });
        if (resolution is null)
        {
            throw Required("resolution");
        }

        if (resolution is not ("local" or "external"))
        {
            throw CalendarRequestException.Validation(
                "resolution",
                "resolution must be local or external.");
        }

        return new ConflictResolveInput(resolution);
    }

    private static CalendarConnectionOwnerType ParseOwnerType(string value) =>
        value.Trim().ToLowerInvariant() switch
        {
            "user" => CalendarConnectionOwnerType.User,
            "organization" => CalendarConnectionOwnerType.Organization,
            _ => throw CalendarRequestException.Validation(
                "ownerType",
                "ownerType must be user or organization."),
        };
}
