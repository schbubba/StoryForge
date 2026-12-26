using StoryForge.App.Security;
using StoryForge.Operations;

namespace StoryForge.App.Web.Calendar;

internal abstract class CalendarOperationalProviderBase : ICalendarEntryProvider
{
    protected CalendarOperationalProviderBase(
        OperationsStore store,
        RbacService rbac,
        string source,
        string readPermission)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(rbac);
        Store = store;
        Rbac = rbac;
        Source = source;
        ReadPermission = readPermission;
    }

    protected OperationsStore Store { get; }

    protected RbacService Rbac { get; }

    protected string ReadPermission { get; }

    public string Source { get; }

    public CalendarProviderOutcome Query(
        CalendarEntriesContext context,
        CancellationToken cancellationToken)
    {
        if (!Rbac.HasAnyPermission(context.Principal, ReadPermission))
        {
            return CalendarProviderOutcome.Denied(Source);
        }

        if (context.ProjectId is not null)
        {
            // The current Operations models have no project relation. A project
            // filter narrows operational overlays out rather than inventing one.
            return CalendarProviderOutcome.Ok(Source, []);
        }

        return QueryAuthorized(context, cancellationToken);
    }

    protected abstract CalendarProviderOutcome QueryAuthorized(
        CalendarEntriesContext context,
        CancellationToken cancellationToken);

    protected bool Can(string permission, CalendarEntriesContext context) =>
        Rbac.HasAnyPermission(context.Principal, permission);

    protected static PlatformCalendarEntriesSourceDto SourceRef(
        string source,
        string sourceId,
        string? operationId = null,
        string? reservationSetId = null,
        string? resourceId = null) =>
        new(
            source,
            sourceId,
            ReservationSetId: reservationSetId,
            OperationId: operationId,
            ResourceId: resourceId);

    protected static bool IsTruncated(int count) =>
        count > CalendarEntryLimits.MaxEntriesPerSource;

    protected static IReadOnlyList<CalendarEntryCandidate> Trim(
        List<CalendarEntryCandidate> entries)
    {
        if (entries.Count <= CalendarEntryLimits.MaxEntriesPerSource)
        {
            return entries;
        }

        return entries
            .OrderBy(item => item.SortAt)
            .ThenBy(item => item.Entry.EntryId, StringComparer.Ordinal)
            .Take(CalendarEntryLimits.MaxEntriesPerSource)
            .ToArray();
    }
}

internal sealed class CalendarCommitmentEntryProvider : CalendarOperationalProviderBase
{
    public CalendarCommitmentEntryProvider(OperationsStore store, RbacService rbac)
        : base(store, rbac, CalendarEntryTypes.Commitment, RbacPermissions.OperationsRead)
    {
    }

    protected override CalendarProviderOutcome QueryAuthorized(
        CalendarEntriesContext context,
        CancellationToken cancellationToken)
    {
        var records = Store.ListCalendarCommitments(
            context.OrganizationId,
            context.From,
            context.To,
            context.OperationId,
            CalendarEntryLimits.MaxEntriesPerSource + 1);
        var canWrite = Can(RbacPermissions.OperationsWrite, context);
        var entries = new List<CalendarEntryCandidate>();
        foreach (var record in records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var windowStart = record.ServiceWindowStart;
            var windowEnd = record.ServiceWindowEnd;
            DateTimeOffset start;
            DateTimeOffset end;
            bool point;
            if (windowStart is not null && windowEnd is not null)
            {
                start = windowStart.Value;
                end = windowEnd.Value;
                point = false;
            }
            else
            {
                var due = record.EffectiveDueAt ?? record.DueAt;
                if (due is null)
                {
                    continue;
                }

                start = due.Value;
                end = due.Value;
                point = true;
            }

            if (start >= context.To || end <= context.From)
            {
                continue;
            }

            var title = string.IsNullOrWhiteSpace(record.Title)
                ? record.Kind
                : record.Title;
            entries.Add(new CalendarEntryCandidate(
                new PlatformCalendarEntryDto(
                    CalendarEntryIds.Create(CalendarEntryTypes.Commitment, record.CommitmentId),
                    CalendarEntryTypes.Commitment,
                    SourceRef(
                        CalendarEntryTypes.Commitment,
                        record.CommitmentId,
                        operationId: record.OperationId),
                    title,
                    start.ToUniversalTime(),
                    end.ToUniversalTime(),
                    point,
                    AllDay: false,
                    StartDate: null,
                    EndDateExclusive: null,
                    record.TimeZone,
                    record.State,
                    CalendarEntryTypes.Commitment,
                    "details",
                    $"/operations/{Uri.EscapeDataString(record.OperationId)}"
                        + $"?commitment={Uri.EscapeDataString(record.CommitmentId)}",
                    EditableInCalendar: false,
                    CalendarEntryActions.Commitment(record.State, canWrite),
                    SourceVersion: null),
                start.ToUniversalTime()));
        }

        var truncated = IsTruncated(records.Count);
        return CalendarProviderOutcome.Ok(Source, Trim(entries), truncated);
    }
}

internal sealed class CalendarWorkItemEntryProvider : CalendarOperationalProviderBase
{
    public CalendarWorkItemEntryProvider(OperationsStore store, RbacService rbac)
        : base(store, rbac, CalendarEntryTypes.WorkItem, RbacPermissions.OperationsRead)
    {
    }

    protected override CalendarProviderOutcome QueryAuthorized(
        CalendarEntriesContext context,
        CancellationToken cancellationToken)
    {
        var records = Store.ListCalendarWorkItems(
            context.OrganizationId,
            context.From,
            context.To,
            context.OperationId,
            CalendarEntryLimits.MaxEntriesPerSource + 1);
        var canWrite = Can(RbacPermissions.OperationsWorkWrite, context);
        var canAssign = Can(RbacPermissions.OperationsWorkAssign, context);
        var entries = new List<CalendarEntryCandidate>();
        foreach (var record in records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (record.DueAt is null)
            {
                continue;
            }

            var due = record.DueAt.Value.ToUniversalTime();
            entries.Add(new CalendarEntryCandidate(
                new PlatformCalendarEntryDto(
                    CalendarEntryIds.Create(CalendarEntryTypes.WorkItem, record.WorkItemId),
                    CalendarEntryTypes.WorkItem,
                    SourceRef(
                        CalendarEntryTypes.WorkItem,
                        record.WorkItemId,
                        operationId: record.OperationId),
                    record.Title,
                    due,
                    due,
                    PointInTime: true,
                    AllDay: false,
                    StartDate: null,
                    EndDateExclusive: null,
                    "UTC",
                    record.Status,
                    CalendarEntryTypes.WorkItem,
                    "details",
                    $"/operations/work-items/{Uri.EscapeDataString(record.WorkItemId)}",
                    EditableInCalendar: false,
                    CalendarEntryActions.WorkItem(record, canWrite, canAssign),
                    SourceVersion: record.Version),
                due));
        }

        var truncated = IsTruncated(records.Count);
        return CalendarProviderOutcome.Ok(Source, Trim(entries), truncated);
    }
}

internal sealed class CalendarDecisionEntryProvider : CalendarOperationalProviderBase
{
    public CalendarDecisionEntryProvider(OperationsStore store, RbacService rbac)
        : base(store, rbac, CalendarEntryTypes.Decision, RbacPermissions.OperationsRead)
    {
    }

    protected override CalendarProviderOutcome QueryAuthorized(
        CalendarEntriesContext context,
        CancellationToken cancellationToken)
    {
        var records = Store.ListCalendarDecisions(
            context.OrganizationId,
            context.From,
            context.To,
            context.OperationId,
            CalendarEntryLimits.MaxEntriesPerSource + 1);
        var canReview = Can(RbacPermissions.OperationsDecisionReview, context);
        var entries = new List<CalendarEntryCandidate>();
        foreach (var record in records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var decision = record.Decision;
            if (decision.DueAt is null)
            {
                continue;
            }

            var due = decision.DueAt.Value.ToUniversalTime();
            var title = string.IsNullOrWhiteSpace(record.WorkItemTitle)
                ? "Decision"
                : record.WorkItemTitle;
            entries.Add(new CalendarEntryCandidate(
                new PlatformCalendarEntryDto(
                    CalendarEntryIds.Create(CalendarEntryTypes.Decision, decision.DecisionId),
                    CalendarEntryTypes.Decision,
                    SourceRef(
                        CalendarEntryTypes.Decision,
                        decision.DecisionId,
                        operationId: decision.OperationId),
                    title,
                    due,
                    due,
                    PointInTime: true,
                    AllDay: false,
                    StartDate: null,
                    EndDateExclusive: null,
                    "UTC",
                    decision.Status,
                    CalendarEntryTypes.Decision,
                    "details",
                    $"/operations/decisions?decision={Uri.EscapeDataString(decision.DecisionId)}",
                    EditableInCalendar: false,
                    CalendarEntryActions.Decision(canReview),
                    SourceVersion: null),
                due));
        }

        var truncated = IsTruncated(records.Count);
        return CalendarProviderOutcome.Ok(Source, Trim(entries), truncated);
    }
}

internal sealed class CalendarReservationEntryProvider : CalendarOperationalProviderBase
{
    public CalendarReservationEntryProvider(OperationsStore store, RbacService rbac)
        : base(store, rbac, CalendarEntryTypes.Reservation, RbacPermissions.OperationsRead)
    {
    }

    protected override CalendarProviderOutcome QueryAuthorized(
        CalendarEntriesContext context,
        CancellationToken cancellationToken)
    {
        var records = Store.ListCalendarReservations(
            context.OrganizationId,
            context.From,
            context.To,
            context.AsOf,
            context.OperationId,
            context.ResourceId,
            CalendarEntryLimits.MaxEntriesPerSource + 1);
        var canWrite = Can(RbacPermissions.OperationsReservationsWrite, context);
        var entries = new List<CalendarEntryCandidate>();
        foreach (var record in records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var reservation = record.Reservation;
            if (reservation.StartAt >= context.To || reservation.EndAt <= context.From)
            {
                continue;
            }

            var title = string.IsNullOrWhiteSpace(record.ResourceName)
                ? "Reservation"
                : record.ResourceName;
            entries.Add(new CalendarEntryCandidate(
                new PlatformCalendarEntryDto(
                    CalendarEntryIds.Create(
                        CalendarEntryTypes.Reservation,
                        reservation.ReservationId),
                    CalendarEntryTypes.Reservation,
                    SourceRef(
                        CalendarEntryTypes.Reservation,
                        reservation.ReservationId,
                        operationId: reservation.OperationId,
                        reservationSetId: reservation.ReservationSetId,
                        resourceId: reservation.ResourceId),
                    title,
                    reservation.StartAt.ToUniversalTime(),
                    reservation.EndAt.ToUniversalTime(),
                    PointInTime: false,
                    AllDay: false,
                    StartDate: null,
                    EndDateExclusive: null,
                    "UTC",
                    reservation.Status,
                    CalendarEntryTypes.Reservation,
                    "details",
                    "/operations/resources?reservationSetId="
                        + Uri.EscapeDataString(reservation.ReservationSetId),
                    EditableInCalendar: false,
                    CalendarEntryActions.Reservation(reservation.Status, canWrite),
                    SourceVersion: reservation.Version),
                reservation.StartAt.ToUniversalTime()));
        }

        var truncated = IsTruncated(records.Count);
        return CalendarProviderOutcome.Ok(Source, Trim(entries), truncated);
    }
}

internal sealed class CalendarAutomationTriggerEntryProvider : CalendarOperationalProviderBase
{
    public CalendarAutomationTriggerEntryProvider(OperationsStore store, RbacService rbac)
        : base(
            store,
            rbac,
            CalendarEntryTypes.AutomationTrigger,
            RbacPermissions.OperationsRulesRead)
    {
    }

    protected override CalendarProviderOutcome QueryAuthorized(
        CalendarEntriesContext context,
        CancellationToken cancellationToken)
    {
        if (context.ResourceId is not null || context.OperationId is not null)
        {
            return CalendarProviderOutcome.Ok(Source, []);
        }

        var records = Store.ListCalendarTriggers(
            context.OrganizationId,
            context.From,
            context.To,
            CalendarEntryLimits.MaxEntriesPerSource + 1);
        var canManage = Can(RbacPermissions.OperationsRulesManage, context);
        var entries = new List<CalendarEntryCandidate>();
        foreach (var record in records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var trigger = record.Trigger;
            if (trigger.NextDueAt is null)
            {
                continue;
            }

            var due = trigger.NextDueAt.Value.ToUniversalTime();
            var title = string.IsNullOrWhiteSpace(record.RuleName)
                ? "Automation schedule"
                : record.RuleName;
            entries.Add(new CalendarEntryCandidate(
                new PlatformCalendarEntryDto(
                    CalendarEntryIds.Create(
                        CalendarEntryTypes.AutomationTrigger,
                        trigger.TriggerId),
                    CalendarEntryTypes.AutomationTrigger,
                    SourceRef(CalendarEntryTypes.AutomationTrigger, trigger.TriggerId),
                    title,
                    due,
                    due,
                    PointInTime: true,
                    AllDay: false,
                    StartDate: null,
                    EndDateExclusive: null,
                    "UTC",
                    trigger.Status,
                    CalendarEntryTypes.AutomationTrigger,
                    "details",
                    $"/operations/rules?trigger={Uri.EscapeDataString(trigger.TriggerId)}",
                    EditableInCalendar: false,
                    CalendarEntryActions.Trigger(trigger.Status, canManage),
                    SourceVersion: null),
                due));
        }

        var truncated = IsTruncated(records.Count);
        return CalendarProviderOutcome.Ok(Source, Trim(entries), truncated);
    }
}
