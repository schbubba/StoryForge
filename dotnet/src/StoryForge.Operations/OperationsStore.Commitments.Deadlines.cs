namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    private static (DateTimeOffset? Due, DateTimeOffset? Start, DateTimeOffset? End)
        NormalizeCommitmentDue(
            DateTimeOffset? dueAt,
            DateTimeOffset? serviceWindowStart,
            DateTimeOffset? serviceWindowEnd)
    {
        var hasDue = dueAt is not null;
        var hasStart = serviceWindowStart is not null;
        var hasEnd = serviceWindowEnd is not null;
        if (hasDue && (hasStart || hasEnd))
        {
            throw new OperationsValidationException(
                "Provide dueAt or a service window, not both.");
        }

        if (!hasDue && (!hasStart || !hasEnd))
        {
            throw new OperationsValidationException(
                "Provide dueAt or both serviceWindowStart and serviceWindowEnd.");
        }

        if (hasStart && hasEnd && serviceWindowEnd!.Value <= serviceWindowStart!.Value)
        {
            throw new OperationsValidationException(
                "serviceWindowEnd must be later than serviceWindowStart.");
        }

        return (
            dueAt?.ToUniversalTime(),
            serviceWindowStart?.ToUniversalTime(),
            serviceWindowEnd?.ToUniversalTime());
    }

    private static string RequireTimeZone(string? value) => RequireIanaTimeZone(value);

    private static string RequireIanaTimeZone(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return OperationsTimeZones.Default;
        }

        return OperationsTimeZones.RequireIana(value);
    }

    private static string NormalizeDeadlineKind(string value)
    {
        var kind = value.Trim().ToLowerInvariant();
        if (!CommitmentDeadlineKinds.IsValid(kind))
        {
            throw new OperationsValidationException(
                "deadlineKind must be fixed, business_days or business_hours.");
        }

        return kind;
    }

    private static void RequireDeadlineAmount(int? amount, string kind)
    {
        if (amount is null)
        {
            throw new OperationsValidationException(
                "deadlineAmount is required when deadlineKind is business_days or business_hours.");
        }

        if (kind == CommitmentDeadlineKinds.BusinessDays)
        {
            if (amount < 1 || amount > OperationsCalendarResolver.HorizonDays)
            {
                throw new OperationsValidationException(
                    $"deadlineAmount for business_days must be between 1 and {OperationsCalendarResolver.HorizonDays}.");
            }

            return;
        }

        if (amount < 1 || amount > OperationsCalendarResolver.HorizonDays * 24)
        {
            throw new OperationsValidationException(
                $"deadlineAmount for business_hours must be between 1 and {OperationsCalendarResolver.HorizonDays * 24}.");
        }
    }

    private static DateTimeOffset ComputeBusinessDeadline(
        OperationsCalendarRecord calendar,
        DateTimeOffset anchor,
        string kind,
        int amount) =>
        kind == CommitmentDeadlineKinds.BusinessDays
            ? OperationsCalendarResolver.AddBusinessDays(calendar, anchor, amount)
            : OperationsCalendarResolver.AddBusinessHours(calendar, anchor, amount);
}
