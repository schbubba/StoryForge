namespace CronusFlow.App.Web.Calendar;

/// <summary>
/// Runs the unified calendar providers in parallel with independent timeouts
/// and source caps. One provider failure or timeout becomes a partial source
/// status and never erases other sources or returns fake entries.
/// </summary>
internal sealed class CalendarEntriesService
{
    private static readonly TimeSpan DefaultProviderTimeout =
        TimeSpan.FromSeconds(5);

    private readonly IReadOnlyDictionary<string, ICalendarEntryProvider> _providers;
    private readonly TimeSpan _providerTimeout;

    public CalendarEntriesService(
        IEnumerable<ICalendarEntryProvider> providers,
        TimeSpan? providerTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        _providers = providers.ToDictionary(
            provider => provider.Source,
            StringComparer.Ordinal);
        _providerTimeout = providerTimeout is { } timeout && timeout > TimeSpan.Zero
            ? timeout
            : DefaultProviderTimeout;
    }

    public async Task<PlatformCalendarEntriesDto> QueryAsync(
        CalendarEntriesContext context,
        int offset,
        int limit,
        string fingerprint,
        DateTimeOffset generatedAt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var requested = context.Sources
            .Where(source => CalendarEntryTypes.IsValid(source))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var tasks = new List<(string Source, Task<CalendarProviderOutcome> Task)>();
        foreach (var source in requested)
        {
            if (!_providers.TryGetValue(source, out var provider))
            {
                continue;
            }

            tasks.Add((source, RunProviderAsync(
                provider,
                context,
                cancellationToken)));
        }

        await Task.WhenAll(tasks.Select(item => item.Task)).ConfigureAwait(false);
        var outcomes = new Dictionary<string, CalendarProviderOutcome>(StringComparer.Ordinal);
        foreach (var (source, task) in tasks)
        {
            outcomes[source] = await task.ConfigureAwait(false);
        }

        var statuses = new List<CalendarSourceStatusDto>();
        var combined = new List<CalendarEntryCandidate>();
        foreach (var source in requested)
        {
            if (!outcomes.TryGetValue(source, out var outcome))
            {
                statuses.Add(new CalendarSourceStatusDto(
                    source,
                    "unavailable",
                    0,
                    "provider_unavailable"));
                continue;
            }

            if (outcome.UnavailableReason is not null)
            {
                statuses.Add(new CalendarSourceStatusDto(
                    source,
                    "unavailable",
                    0,
                    outcome.UnavailableReason));
                continue;
            }

            if (outcome.Forbidden)
            {
                statuses.Add(new CalendarSourceStatusDto(
                    source,
                    "forbidden",
                    0,
                    "missing_permission"));
                continue;
            }

            var capped = outcome.Truncated
                || outcome.Entries.Count > CalendarEntryLimits.MaxEntriesPerSource;
            var entries = outcome.Entries.Count > CalendarEntryLimits.MaxEntriesPerSource
                ? outcome.Entries
                    .OrderBy(item => item.SortAt)
                    .ThenBy(item => item.Entry.EntryId, StringComparer.Ordinal)
                    .Take(CalendarEntryLimits.MaxEntriesPerSource)
                    .ToArray()
                : outcome.Entries;
            statuses.Add(new CalendarSourceStatusDto(
                source,
                capped ? "truncated" : "ok",
                entries.Count,
                capped ? "source_cap" : null));
            combined.AddRange(entries);
        }

        var sorted = combined
            .OrderBy(item => item.SortAt)
            .ThenBy(item => item.Entry.EntryType, StringComparer.Ordinal)
            .ThenBy(item => item.Entry.EntryId, StringComparer.Ordinal)
            .ToArray();
        var safeOffset = Math.Max(offset, 0);
        var safeLimit = Math.Clamp(
            limit,
            1,
            CalendarEntryLimits.MaxPageLimit);
        var page = safeOffset >= sorted.Length
            ? []
            : sorted
                .Skip(safeOffset)
                .Take(safeLimit)
                .Select(item => item.Entry)
                .ToArray();
        var nextOffset = safeOffset + page.Length;
        var nextCursor = nextOffset < sorted.Length && page.Length > 0
            ? CalendarEntryCursor.Encode(nextOffset, fingerprint)
            : null;
        return new PlatformCalendarEntriesDto(
            context.AsOf,
            generatedAt,
            context.DisplayTimeZone,
            new CalendarEntriesRangeDto(context.From, context.To),
            page,
            nextCursor,
            statuses.Any(status => status.Status == "truncated"),
            statuses);
    }

    private async Task<CalendarProviderOutcome> RunProviderAsync(
        ICalendarEntryProvider provider,
        CalendarEntriesContext context,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        Task<CalendarProviderOutcome> task;
        try
        {
            task = Task.Run(
                () => provider.Query(context, timeoutCts.Token),
                timeoutCts.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return CalendarProviderOutcome.Unavailable(
                provider.Source,
                "provider_error");
        }

        var timeout = Task.Delay(_providerTimeout, timeoutCts.Token);
        var completed = await Task.WhenAny(task, timeout).ConfigureAwait(false);
        if (completed != task)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                timeoutCts.Cancel();
                ObserveFailure(task);
                throw new OperationCanceledException(cancellationToken);
            }

            timeoutCts.Cancel();
            ObserveFailure(task);
            return CalendarProviderOutcome.Unavailable(
                provider.Source,
                "provider_timeout");
        }

        timeoutCts.Cancel();
        try
        {
            return await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return CalendarProviderOutcome.Unavailable(
                provider.Source,
                "provider_timeout");
        }
        catch (Exception)
        {
            return CalendarProviderOutcome.Unavailable(
                provider.Source,
                "provider_error");
        }
    }

    private static void ObserveFailure(Task task)
    {
        _ = task.ContinueWith(
            completed => _ = completed.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted
                | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }
}
