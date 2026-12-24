using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    public ResourceAvailabilityRecord GetResourceAvailability(
        string organizationId,
        string resourceId,
        DateTimeOffset from,
        DateTimeOffset to,
        DateTimeOffset asOf)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(resourceId, "resourceId");
        var fromUtc = from.ToUniversalTime();
        var toUtc = to.ToUniversalTime();
        var asOfUtc = asOf.ToUniversalTime();
        ValidateAvailabilityRange(fromUtc, toUtc);
        lock (_gate)
        {
            using var connection = Open();
            return ComputeAvailability(
                connection, null, organizationId, resourceId, fromUtc, toUtc, asOfUtc)
                ?? throw new OperationsNotFoundException("resource", resourceId);
        }
    }

    public ResourceAlternativesRecord GetResourceAlternatives(
        string organizationId,
        string resourceId,
        DateTimeOffset from,
        DateTimeOffset to,
        int quantity,
        DateTimeOffset asOf,
        int limit = 5)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(resourceId, "resourceId");
        var fromUtc = from.ToUniversalTime();
        var toUtc = to.ToUniversalTime();
        var asOfUtc = asOf.ToUniversalTime();
        ValidateAvailabilityRange(fromUtc, toUtc);
        if (quantity < 1)
        {
            throw new OperationsValidationException("quantity must be at least 1.");
        }

        if (limit < 1 || limit > 20)
        {
            throw new OperationsValidationException("limit must be between 1 and 20.");
        }

        var duration = toUtc - fromUtc;
        if (duration > TimeSpan.FromDays(7))
        {
            throw new OperationsValidationException(
                "Alternative search duration must not exceed 7 days.");
        }

        var horizonEnd = fromUtc.AddDays(7);
        lock (_gate)
        {
            using var connection = Open();
            var resource = LoadResourceRow(connection, null, organizationId, resourceId)
                ?? throw new OperationsNotFoundException("resource", resourceId);
            if (quantity > resource.Capacity)
            {
                throw new OperationsValidationException(
                    "quantity must be between 1 and resource capacity.");
            }

            var availability = ComputeAvailability(
                connection, null, organizationId, resourceId,
                fromUtc, horizonEnd, asOfUtc)!;
            var alternatives = new List<ResourceAlternativeRecord>();
            foreach (var window in availability.Windows)
            {
                if (alternatives.Count >= limit)
                {
                    break;
                }

                if (window.RemainingCapacity < quantity)
                {
                    continue;
                }

                var earliestStart = window.StartAt.AddSeconds(resource.SetupBufferSeconds);
                var latestEnd = window.EndAt.AddSeconds(-resource.TeardownBufferSeconds);
                var candidateEnd = earliestStart + duration;
                if (candidateEnd <= latestEnd
                    && !(earliestStart == fromUtc && candidateEnd == toUtc))
                {
                    alternatives.Add(new ResourceAlternativeRecord(
                        resourceId,
                        earliestStart,
                        candidateEnd,
                        quantity,
                        window.RemainingCapacity));
                    continue;
                }

                if (resource.Status != OperationsResourceStatuses.Active)
                {
                    continue;
                }

                var nextStart = earliestStart > toUtc ? earliestStart : toUtc;
                var nextEnd = nextStart + duration;
                if (nextEnd <= latestEnd
                    && !(nextStart == fromUtc && nextEnd == toUtc))
                {
                    alternatives.Add(new ResourceAlternativeRecord(
                        resourceId,
                        nextStart,
                        nextEnd,
                        quantity,
                        window.RemainingCapacity));
                }
            }

            return new ResourceAlternativesRecord(
                resourceId,
                fromUtc,
                toUtc,
                asOfUtc,
                quantity,
                alternatives.Take(limit).ToArray());
        }
    }

    private static ResourceAvailabilityRecord? ComputeAvailability(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string resourceId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        DateTimeOffset asOfUtc)
    {
        var resource = LoadResourceRow(connection, transaction, organizationId, resourceId);
        if (resource is null)
        {
            return null;
        }

        var calendar = resource.CalendarId is null
            ? null
            : LoadCalendarRow(connection, transaction, organizationId, resource.CalendarId);
        var baseWindows = ResourceOpenWindows(
            resource, calendar, fromUtc, toUtc, includeExceptions: true);
        var blocking = LoadBlockingReservations(
            connection, transaction, organizationId, resourceId, asOfUtc);
        var conflicts = blocking
            .Where(item => item.OccupiedStartUtc < toUtc && item.OccupiedEndUtc > fromUtc)
            .Select(item => item.Record)
            .ToArray();
        var windows = resource.Status == OperationsResourceStatuses.Active
            ? BuildAvailabilityWindows(resource, baseWindows, blocking, fromUtc, toUtc)
            : [];
        return new ResourceAvailabilityRecord(
            resource.ResourceId,
            resource.ResourceTypeId,
            resource.CapacityShape,
            resource.TimeZone,
            fromUtc,
            toUtc,
            asOfUtc,
            resource.Capacity,
            windows,
            conflicts,
            resource.Exceptions);
    }

    private static List<BlockingReservation> LoadBlockingReservations(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string resourceId,
        DateTimeOffset asOfUtc)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT reservation_id, reservation_set_id, resource_id, status, quantity,
                   start_at, end_at, blocked_start_at, blocked_end_at, hold_expires_at,
                   min_gap_seconds
            FROM reservations
            WHERE organization_id = $organization
              AND resource_id = $resource
              AND (status = 'confirmed'
                OR (status = 'held' AND hold_expires_at IS NOT NULL
                    AND hold_expires_at > $asOf))
            ORDER BY blocked_start_at, reservation_id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$resource", resourceId);
        Add(command, "$asOf", Timestamp(asOfUtc));
        using var reader = command.ExecuteReader();
        var result = new List<BlockingReservation>();
        while (reader.Read())
        {
            var record = new ResourceBlockingReservationRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetInt32(4),
                ParseTimestamp(reader.GetString(5)),
                ParseTimestamp(reader.GetString(6)),
                ParseTimestamp(reader.GetString(7)),
                ParseTimestamp(reader.GetString(8)),
                reader.IsDBNull(9) ? null : ParseTimestamp(reader.GetString(9)));
            var gap = reader.GetInt32(10);
            result.Add(new BlockingReservation(
                record,
                record.BlockedStartAt.AddSeconds(-gap),
                record.BlockedEndAt.AddSeconds(gap)));
        }

        return result;
    }

    private static List<ResourceAvailabilityWindowRecord> BuildAvailabilityWindows(
        ResourceRecord resource,
        IReadOnlyList<OperationsCalendarInterval> baseWindows,
        IReadOnlyList<BlockingReservation> blocking,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc)
    {
        var result = new List<ResourceAvailabilityWindowRecord>();
        if (resource.Capacity <= 0)
        {
            return result;
        }

        foreach (var baseWindow in baseWindows)
        {
            var start = baseWindow.StartUtc > fromUtc ? baseWindow.StartUtc : fromUtc;
            var end = baseWindow.EndUtc < toUtc ? baseWindow.EndUtc : toUtc;
            if (end <= start)
            {
                continue;
            }

            var cuts = new List<DateTimeOffset> { start, end };
            foreach (var item in blocking)
            {
                if (item.OccupiedStartUtc < end && item.OccupiedEndUtc > start)
                {
                    var clipStart = item.OccupiedStartUtc > start
                        ? item.OccupiedStartUtc : start;
                    var clipEnd = item.OccupiedEndUtc < end ? item.OccupiedEndUtc : end;
                    if (clipStart > start && clipStart < end)
                    {
                        cuts.Add(clipStart);
                    }

                    if (clipEnd > start && clipEnd < end)
                    {
                        cuts.Add(clipEnd);
                    }
                }
            }

            cuts.Sort();
            var points = cuts.Distinct().ToArray();
            for (var index = 0; index < points.Length - 1; index++)
            {
                var segmentStart = points[index];
                var segmentEnd = points[index + 1];
                if (segmentEnd <= segmentStart)
                {
                    continue;
                }

                var midpoint = segmentStart + TimeSpan.FromTicks(
                    (segmentEnd - segmentStart).Ticks / 2);
                var used = blocking
                    .Where(item =>
                        item.OccupiedStartUtc <= midpoint && midpoint < item.OccupiedEndUtc)
                    .Sum(item => item.Record.Quantity);
                var remaining = resource.Capacity - used;
                if (remaining <= 0)
                {
                    continue;
                }

                if (result.Count > 0
                    && result[^1].RemainingCapacity == remaining
                    && result[^1].EndAt == segmentStart)
                {
                    result[^1] = result[^1] with { EndAt = segmentEnd };
                }
                else
                {
                    result.Add(new ResourceAvailabilityWindowRecord(
                        segmentStart, segmentEnd, remaining));
                }
            }
        }

        return result;
    }

    private static List<OperationsCalendarInterval> ResourceOpenWindows(
        ResourceRecord resource,
        OperationsCalendarRecord? calendar,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        bool includeExceptions)
    {
        var intervals = new List<OperationsCalendarInterval>();
        var hasCalendar = resource.CalendarId is not null && calendar is not null;
        var hasWeekly = resource.WeeklyWindows.Count > 0;
        if (hasCalendar && calendar is not null)
        {
            var zone = OperationsTimeZones.Find(calendar.TimeZone);
            var firstDate = DateOnly.FromDateTime(
                    TimeZoneInfo.ConvertTime(fromUtc, zone).DateTime)
                .AddDays(-1);
            var lastDate = DateOnly.FromDateTime(
                    TimeZoneInfo.ConvertTime(toUtc, zone).DateTime)
                .AddDays(1);
            for (var date = firstDate; date <= lastDate; date = date.AddDays(1))
            {
                intervals.AddRange(OperationsCalendarResolver.GetOpenWindows(calendar, date));
            }

            intervals = MergeIntervals(intervals)
                .Where(item => item.StartUtc < toUtc && item.EndUtc > fromUtc)
                .Select(item => new OperationsCalendarInterval(
                    item.StartUtc < fromUtc ? fromUtc : item.StartUtc,
                    item.EndUtc > toUtc ? toUtc : item.EndUtc))
                .Where(item => item.EndUtc > item.StartUtc)
                .ToList();
        }

        var weeklyIntervals = new List<OperationsCalendarInterval>();
        if (hasWeekly)
        {
            weeklyIntervals = WeeklyOpenWindows(
                resource.TimeZone, resource.WeeklyWindows, fromUtc, toUtc);
        }

        if (hasCalendar && hasWeekly)
        {
            intervals = IntersectIntervals(intervals, weeklyIntervals);
        }
        else if (hasWeekly)
        {
            intervals = weeklyIntervals;
        }
        else if (!hasCalendar)
        {
            intervals = [new OperationsCalendarInterval(fromUtc, toUtc)];
        }

        if (includeExceptions && resource.Exceptions.Count > 0)
        {
            var exceptions = resource.Exceptions
                .Select(item => new OperationsCalendarInterval(item.StartsAt, item.EndsAt))
                .OrderBy(item => item.StartUtc)
                .ToArray();
            intervals = SubtractIntervals(intervals, exceptions);
        }

        return MergeIntervals(intervals)
            .Where(item => item.StartUtc < toUtc && item.EndUtc > fromUtc)
            .Select(item => new OperationsCalendarInterval(
                item.StartUtc < fromUtc ? fromUtc : item.StartUtc,
                item.EndUtc > toUtc ? toUtc : item.EndUtc))
            .Where(item => item.EndUtc > item.StartUtc)
            .ToList();
    }

    private static List<OperationsCalendarInterval> WeeklyOpenWindows(
        string timeZone,
        IReadOnlyList<OperationsCalendarWeeklyWindow> weekly,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc)
    {
        var zone = OperationsTimeZones.Find(timeZone);
        var firstDate = DateOnly.FromDateTime(
                TimeZoneInfo.ConvertTime(fromUtc, zone).DateTime)
            .AddDays(-1);
        var lastDate = DateOnly.FromDateTime(
                TimeZoneInfo.ConvertTime(toUtc, zone).DateTime)
            .AddDays(1);
        var intervals = new List<OperationsCalendarInterval>();
        for (var date = firstDate; date <= lastDate; date = date.AddDays(1))
        {
            var day = OperationsCalendarValidation.DayToken(date);
            foreach (var window in weekly.Where(item =>
                         string.Equals(item.DayOfWeek, day, StringComparison.Ordinal)))
            {
                var start = OperationsCalendarResolver.ResolveLocal(
                    zone,
                    date,
                    OperationsCalendarValidation.ToMinutes(window.Start, "weeklyWindows.start"));
                var end = OperationsCalendarResolver.ResolveLocal(
                    zone,
                    date,
                    OperationsCalendarValidation.ToMinutes(window.End, "weeklyWindows.end"));
                if (end > start)
                {
                    intervals.Add(new OperationsCalendarInterval(start, end));
                }
            }
        }

        return MergeIntervals(intervals)
            .Where(item => item.StartUtc < toUtc && item.EndUtc > fromUtc)
            .Select(item => new OperationsCalendarInterval(
                item.StartUtc < fromUtc ? fromUtc : item.StartUtc,
                item.EndUtc > toUtc ? toUtc : item.EndUtc))
            .Where(item => item.EndUtc > item.StartUtc)
            .ToList();
    }

    private static bool IsBlockedIntervalOpen(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        ResourceRecord resource,
        OperationsCalendarRecord? calendar,
        DateTimeOffset blockedStart,
        DateTimeOffset blockedEnd)
    {
        var windows = ResourceOpenWindows(
            resource, calendar, blockedStart, blockedEnd, includeExceptions: true);
        return windows.Any(window =>
            window.StartUtc <= blockedStart && blockedEnd <= window.EndUtc);
    }

    private static void ValidateAvailabilityRange(DateTimeOffset fromUtc, DateTimeOffset toUtc)
    {
        if (toUtc <= fromUtc)
        {
            throw new OperationsValidationException("to must be later than from.");
        }

        if ((toUtc - fromUtc).TotalDays > MaxAvailabilityRangeDays)
        {
            throw new OperationsValidationException(
                $"Availability range must not exceed {MaxAvailabilityRangeDays} days.");
        }
    }

    private static List<OperationsCalendarInterval> MergeIntervals(
        IEnumerable<OperationsCalendarInterval> intervals)
    {
        var ordered = intervals
            .Where(item => item.EndUtc > item.StartUtc)
            .OrderBy(item => item.StartUtc)
            .ThenBy(item => item.EndUtc)
            .ToList();
        var merged = new List<OperationsCalendarInterval>();
        foreach (var interval in ordered)
        {
            if (merged.Count > 0 && interval.StartUtc <= merged[^1].EndUtc)
            {
                if (interval.EndUtc > merged[^1].EndUtc)
                {
                    merged[^1] = merged[^1] with { EndUtc = interval.EndUtc };
                }

                continue;
            }

            merged.Add(interval);
        }

        return merged;
    }

    private static List<OperationsCalendarInterval> IntersectIntervals(
        IReadOnlyList<OperationsCalendarInterval> left,
        IReadOnlyList<OperationsCalendarInterval> right)
    {
        var a = MergeIntervals(left);
        var b = MergeIntervals(right);
        var result = new List<OperationsCalendarInterval>();
        var i = 0;
        var j = 0;
        while (i < a.Count && j < b.Count)
        {
            var start = a[i].StartUtc > b[j].StartUtc ? a[i].StartUtc : b[j].StartUtc;
            var end = a[i].EndUtc < b[j].EndUtc ? a[i].EndUtc : b[j].EndUtc;
            if (end > start)
            {
                result.Add(new OperationsCalendarInterval(start, end));
            }

            if (a[i].EndUtc <= b[j].EndUtc)
            {
                i++;
            }
            else
            {
                j++;
            }
        }

        return MergeIntervals(result);
    }

    private static List<OperationsCalendarInterval> SubtractIntervals(
        IReadOnlyList<OperationsCalendarInterval> bases,
        IReadOnlyList<OperationsCalendarInterval> excluded)
    {
        var result = new List<OperationsCalendarInterval>();
        var orderedExcluded = MergeIntervals(excluded);
        foreach (var baseInterval in MergeIntervals(bases))
        {
            var pieces = new List<OperationsCalendarInterval> { baseInterval };
            foreach (var cut in orderedExcluded)
            {
                var next = new List<OperationsCalendarInterval>();
                foreach (var piece in pieces)
                {
                    if (cut.EndUtc <= piece.StartUtc || cut.StartUtc >= piece.EndUtc)
                    {
                        next.Add(piece);
                        continue;
                    }

                    if (piece.StartUtc < cut.StartUtc)
                    {
                        next.Add(new OperationsCalendarInterval(
                            piece.StartUtc, cut.StartUtc));
                    }

                    if (cut.EndUtc < piece.EndUtc)
                    {
                        next.Add(new OperationsCalendarInterval(
                            cut.EndUtc, piece.EndUtc));
                    }
                }

                pieces = next;
                if (pieces.Count == 0)
                {
                    break;
                }
            }

            result.AddRange(pieces);
        }

        return MergeIntervals(result);
    }

    private sealed record BlockingReservation(
        ResourceBlockingReservationRecord Record,
        DateTimeOffset OccupiedStartUtc,
        DateTimeOffset OccupiedEndUtc);
}
