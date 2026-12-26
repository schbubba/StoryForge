using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StoryForge.Operations;

namespace StoryForge.App.Web.Calendar;

internal static class CalendarEntryIds
{
    public static string Create(
        string entryType,
        string sourceId,
        string? occurrenceKey = null)
    {
        var material = occurrenceKey is null
            ? $"{entryType}\n{sourceId}"
            : $"{entryType}\n{sourceId}\n{occurrenceKey}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(material));
        return "cal_" + Convert.ToHexString(hash, 0, 16).ToLowerInvariant();
    }
}

internal static class CalendarEntryCursor
{
    public static string Encode(int offset, string fingerprint)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(
            new CursorPayload(offset, fingerprint));
        return Convert.ToBase64String(payload)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public static int Decode(string? value, string expectedFingerprint)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > CalendarEntryLimits.MaxCursorLength)
        {
            throw CalendarRequestException.Validation(
                "cursor",
                "cursor is not a valid server cursor.");
        }

        try
        {
            var padded = value.Replace('-', '+').Replace('_', '/');
            padded += new string('=', (4 - (padded.Length % 4)) % 4);
            var bytes = Convert.FromBase64String(padded);
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("offset", out var offsetElement)
                || !offsetElement.TryGetInt32(out var offset)
                || offset < 0
                || !root.TryGetProperty("fingerprint", out var fingerprintElement)
                || fingerprintElement.ValueKind != JsonValueKind.String
                || !string.Equals(
                    fingerprintElement.GetString(),
                    expectedFingerprint,
                    StringComparison.Ordinal))
            {
                throw new FormatException();
            }

            return offset;
        }
        catch (Exception exception) when (
            exception is FormatException or JsonException
                or InvalidOperationException or ArgumentException)
        {
            throw CalendarRequestException.Validation(
                "cursor",
                "cursor is not a valid server cursor for this query.");
        }
    }

    private sealed record CursorPayload(
        [property: System.Text.Json.Serialization.JsonPropertyName("offset")] int Offset,
        [property: System.Text.Json.Serialization.JsonPropertyName("fingerprint")] string Fingerprint);
}

internal static class CalendarEntriesFingerprint
{
    public static string Create(
        string organizationId,
        string principalId,
        CalendarEntriesRequest request,
        string displayTimeZone)
    {
        var builder = new StringBuilder();
        builder.Append(organizationId).Append('\n');
        builder.Append(principalId).Append('\n');
        builder.Append(Format(request.From)).Append('\n');
        builder.Append(Format(request.To)).Append('\n');
        builder.Append(displayTimeZone).Append('\n');
        builder.Append(string.Join(',', request.Sources.Order(StringComparer.Ordinal)))
            .Append('\n');
        builder.Append(string.Join(',', request.CalendarIds.Order(StringComparer.Ordinal)))
            .Append('\n');
        builder.Append(request.ProjectId ?? string.Empty).Append('\n');
        builder.Append(request.OperationId ?? string.Empty).Append('\n');
        builder.Append(request.ResourceId ?? string.Empty).Append('\n');
        builder.Append(request.IncludeCancelled ? '1' : '0').Append('\n');
        builder.Append(request.RequestedAsOf is { } asOf ? Format(asOf) : "now")
            .Append('\n');
        builder.Append(request.Limit.ToString(CultureInfo.InvariantCulture));
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string Format(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
}

internal static class CalendarEntryActions
{
    public const string Open = "open";
    public const string EditInCalendar = "edit_in_calendar";
    public const string EditInOwner = "edit_in_owner";
    public const string FulfillCommitment = "fulfill_commitment";
    public const string CancelCommitment = "cancel_commitment";
    public const string CompleteWorkItem = "complete_work_item";
    public const string CancelWorkItem = "cancel_work_item";
    public const string AssignWorkItem = "assign_work_item";
    public const string Decide = "decide";
    public const string ConfirmReservation = "confirm_reservation";
    public const string MoveReservation = "move_reservation";
    public const string CancelReservation = "cancel_reservation";
    public const string FulfillReservation = "fulfill_reservation";
    public const string MarkNoShow = "mark_no_show";
    public const string RetryTrigger = "retry_trigger";
    public const string ToggleTrigger = "toggle_trigger";

    public static readonly IReadOnlyList<string> Vocabulary =
    [
        Open,
        EditInCalendar,
        EditInOwner,
        FulfillCommitment,
        CancelCommitment,
        CompleteWorkItem,
        CancelWorkItem,
        AssignWorkItem,
        Decide,
        ConfirmReservation,
        MoveReservation,
        CancelReservation,
        FulfillReservation,
        MarkNoShow,
        RetryTrigger,
        ToggleTrigger,
    ];

    public static IReadOnlyList<string> Native(bool editable) =>
        editable ? [Open, EditInCalendar] : [Open];

    public static IReadOnlyList<string> Commitment(
        string state,
        bool canWrite)
    {
        var actions = new List<string> { Open };
        if (canWrite && !CommitmentStates.IsTerminal(state))
        {
            actions.Add(EditInOwner);
            actions.Add(FulfillCommitment);
            actions.Add(CancelCommitment);
        }

        return actions;
    }

    public static IReadOnlyList<string> WorkItem(
        WorkItemRecord item,
        bool canWrite,
        bool canAssign)
    {
        var actions = new List<string> { Open };
        if (!WorkItemStates.IsTerminal(item.Status))
        {
            if (canWrite)
            {
                actions.Add(EditInOwner);
                if (string.Equals(
                        item.Status,
                        WorkItemStates.InProgress,
                        StringComparison.Ordinal))
                {
                    actions.Add(CompleteWorkItem);
                }

                if (WorkItemStates.CanTransition(item.Status, WorkItemStates.Cancelled))
                {
                    actions.Add(CancelWorkItem);
                }
            }

            if (canAssign
                && item.AssigneeType is null
                && (string.Equals(item.Status, WorkItemStates.Open, StringComparison.Ordinal)
                    || string.Equals(
                        item.Status,
                        WorkItemStates.Assigned,
                        StringComparison.Ordinal)))
            {
                actions.Add(AssignWorkItem);
            }
        }

        return actions;
    }

    public static IReadOnlyList<string> Decision(bool canReview) =>
        canReview ? [Open, Decide] : [Open];

    public static IReadOnlyList<string> Reservation(
        string status,
        bool canWrite)
    {
        var actions = new List<string> { Open };
        if (!canWrite)
        {
            return actions;
        }

        if (string.Equals(status, OperationsReservationStatuses.Held, StringComparison.Ordinal))
        {
            actions.Add(ConfirmReservation);
        }

        if (status is OperationsReservationStatuses.Held
            or OperationsReservationStatuses.Confirmed)
        {
            actions.Add(MoveReservation);
            actions.Add(CancelReservation);
        }

        if (string.Equals(status, OperationsReservationStatuses.Confirmed, StringComparison.Ordinal))
        {
            actions.Add(FulfillReservation);
            actions.Add(MarkNoShow);
        }

        return actions;
    }

    public static IReadOnlyList<string> Trigger(
        string status,
        bool canManage)
    {
        var actions = new List<string> { Open };
        if (!canManage)
        {
            return actions;
        }

        if (string.Equals(status, TriggerStatuses.Failed, StringComparison.Ordinal))
        {
            actions.Add(RetryTrigger);
        }

        if (status is TriggerStatuses.Scheduled or TriggerStatuses.Due)
        {
            actions.Add(ToggleTrigger);
        }

        return actions;
    }
}
