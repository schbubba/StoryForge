using System.Globalization;
using System.Text.Json;
using StoryForge.App.Security;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Diagnostics;

namespace StoryForge.App.Web.Settings;

/// <summary>
/// Reads occurrences from the host store and the runtime admin route and
/// presents one redacted, merged view. Host rows win when an id appears in
/// both stores.
/// </summary>
internal sealed class DiagnosticsOccurrenceReader : IDisposable
{
    private readonly WorkflowRunStore? _store;
    private readonly DiagnosticsRuntimeClient _runtime;

    public DiagnosticsOccurrenceReader(
        WorkflowRunStore? store,
        Uri? runtimeBaseAddress = null,
        string? bearerToken = null,
        HttpClient? httpClient = null)
    {
        _store = store;
        _runtime = new DiagnosticsRuntimeClient(
            runtimeBaseAddress,
            bearerToken,
            httpClient);
    }

    public async Task<DiagnosticOccurrenceListDto> QueryAsync(
        DiagnosticOccurrenceQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var limit = Math.Clamp(query.Limit <= 0 ? 50 : query.Limit, 1, 100);
        var offset = Math.Max(0, query.Offset);
        var wanted = offset > int.MaxValue - limit
            ? int.MaxValue
            : Math.Max(offset + limit, limit);
        var fetchQuery = query with { Limit = wanted, Offset = 0 };

        var local = _store is null
            ? new DiagnosticOccurrencePage
            {
                Items = [],
                Total = 0,
                Limit = wanted,
                Offset = 0,
            }
            : _store.QueryDiagnosticOccurrences(fetchQuery);
        var localIds = _store is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : _store.QueryDiagnosticOccurrenceIds(query);
        var runtimeIdsTask = _runtime.QueryIdsAsync(query, cancellationToken);
        var runtimeTask = _runtime.QueryOccurrencesAsync(fetchQuery, cancellationToken);
        await Task.WhenAll(runtimeIdsTask, runtimeTask).ConfigureAwait(false);
        var (runtimeIds, idsUnavailable) = await runtimeIdsTask.ConfigureAwait(false);
        var (runtime, runtimeTotal, runtimeUnavailable) = await runtimeTask
            .ConfigureAwait(false);
        var localItems = local.Items ?? [];
        var merged = Merge(localItems, runtime);
        var page = merged.Skip(offset).Take(limit).ToArray();
        var duplicateIds = runtimeIds is not null
            ? localIds.Count(id => runtimeIds.Contains(id))
            : runtime.Count(item => localIds.Contains(item.OccurrenceId));
        var pageEnd = offset > int.MaxValue - page.Length
            ? int.MaxValue
            : offset + page.Length;
        var total = Math.Max(
            pageEnd,
            local.Total + runtimeTotal - duplicateIds);
        return new DiagnosticOccurrenceListDto(
            page.Select(ToDto).ToArray(),
            total,
            limit,
            offset,
            runtimeUnavailable || idsUnavailable);
    }

    public async Task<DiagnosticOccurrenceDto?> GetAsync(
        string occurrenceId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(occurrenceId))
        {
            return null;
        }

        if (_store is not null)
        {
            var local = _store.GetDiagnosticOccurrence(occurrenceId);
            if (local is not null)
            {
                return ToDto(local);
            }
        }

        var runtime = await _runtime
            .GetOccurrenceAsync(occurrenceId, cancellationToken)
            .ConfigureAwait(false);
        return runtime is null ? null : ToDto(runtime);
    }

    public async Task<DiagnosticFingerprintListDto> FingerprintsAsync(
        DiagnosticOccurrenceQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var limit = Math.Clamp(query.Limit <= 0 ? 50 : query.Limit, 1, 100);
        var normalized = query with { Limit = limit, Offset = 0 };
        const int aggregationLimit = 500;
        var local = _store is null
            ? []
            : _store.QueryDiagnosticFingerprintSummaries(
                normalized,
                limit: aggregationLimit);
        var localIds = _store is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : _store.QueryDiagnosticOccurrenceIds(normalized);
        var (runtimeIds, idsUnavailable) = await _runtime
            .QueryIdsAsync(normalized, cancellationToken)
            .ConfigureAwait(false);
        var runtime = new List<DiagnosticFingerprintSummary>();
        var unavailable = idsUnavailable;
        if (!idsUnavailable)
        {
            var excluded = runtimeIds is null
                ? []
                : localIds.Where(runtimeIds.Contains).ToArray();
            var (summaries, fingerprintsUnavailable) =
                await _runtime.QueryFingerprintsAsync(
                        normalized with { Limit = aggregationLimit },
                        excluded,
                        cancellationToken)
                    .ConfigureAwait(false);
            runtime.AddRange(summaries);
            unavailable = fingerprintsUnavailable;
        }

        var groups = new Dictionary<string, DiagnosticFingerprintSummary>(
            StringComparer.Ordinal);
        foreach (var summary in local)
        {
            groups[$"{summary.FingerprintVersion}:{summary.Fingerprint}"] = summary;
        }

        foreach (var summary in runtime)
        {
            var key = $"{summary.FingerprintVersion}:{summary.Fingerprint}";
            if (groups.TryGetValue(key, out var existing))
            {
                groups[key] = existing with
                {
                    Count = existing.Count + summary.Count,
                    FirstSeenAt = summary.FirstSeenAt < existing.FirstSeenAt
                        ? summary.FirstSeenAt
                        : existing.FirstSeenAt,
                    LastSeenAt = summary.LastSeenAt > existing.LastSeenAt
                        ? summary.LastSeenAt
                        : existing.LastSeenAt,
                };
            }
            else
            {
                groups[key] = summary;
            }
        }

        var items = groups.Values
            .OrderByDescending(item => item.Count)
            .ThenByDescending(item => item.LastSeenAt)
            .Take(limit)
            .Select(item => new DiagnosticFingerprintSummaryDto(
                item.Fingerprint,
                item.FingerprintVersion,
                item.Code,
                item.Severity,
                item.Category,
                Redact(item.Message),
                item.Count,
                item.FirstSeenAt,
                item.LastSeenAt))
            .ToArray();
        return new DiagnosticFingerprintListDto(items, unavailable);
    }

    public void Dispose()
    {
        _runtime.Dispose();
    }

    public static DiagnosticOccurrenceQuery Normalize(
        DiagnosticOccurrenceQuery query,
        DateTimeOffset? now = null)
    {
        var at = now ?? DateTimeOffset.UtcNow;
        var since = query.Since ?? at.AddHours(-24);
        if (since < at.AddDays(-30))
        {
            since = at.AddDays(-30);
        }

        if (since > at)
        {
            since = at;
        }

        var until = query.Until ?? at;
        if (until < since)
        {
            until = since;
        }

        return query with
        {
            Since = since,
            Until = until,
            Limit = Math.Clamp(query.Limit <= 0 ? 50 : query.Limit, 1, 100),
            Offset = Math.Max(0, query.Offset),
        };
    }

    public static DateTimeOffset ParseTime(string value, DateTimeOffset now, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"{name} requires a value.");
        }

        var trimmed = value.Trim();
        if (TryParseDuration(trimmed, out var duration))
        {
            return now - duration;
        }

        if (DateTimeOffset.TryParse(
                trimmed,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
        {
            return parsed.ToUniversalTime();
        }

        throw new ArgumentException(
            $"{name} must be an ISO 8601 time or a duration such as 24h or 7d.");
    }

    public static bool TryParseDuration(string value, out TimeSpan duration)
    {
        duration = default;
        if (value.Length < 2)
        {
            return false;
        }

        var unit = char.ToLowerInvariant(value[^1]);
        if (!double.TryParse(
                value[..^1],
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var amount)
            || amount < 0
            || double.IsNaN(amount)
            || double.IsInfinity(amount))
        {
            return false;
        }

        duration = unit switch
        {
            's' => TimeSpan.FromSeconds(amount),
            'm' => TimeSpan.FromMinutes(amount),
            'h' => TimeSpan.FromHours(amount),
            'd' => TimeSpan.FromDays(amount),
            _ => default,
        };
        return duration != default || amount == 0 && unit is 's' or 'm' or 'h' or 'd';
    }

    public static DiagnosticOccurrenceDto ToDto(ErrorOccurrence occurrence) => new(
        occurrence.Schema,
        occurrence.OccurrenceId,
        occurrence.Timestamp,
        DiagnosticContract.WireValue(occurrence.Severity),
        occurrence.Code,
        DiagnosticContract.WireValue(occurrence.Category),
        DiagnosticContract.WireValue(occurrence.SourceBoundary),
        occurrence.Operation,
        Redact(occurrence.Message),
        occurrence.TraceId,
        occurrence.RequestId,
        occurrence.ParentOccurrenceId,
        occurrence.RunId,
        occurrence.StepId,
        occurrence.Attempt,
        occurrence.ProjectId,
        occurrence.WorkflowId,
        occurrence.WorkflowVersion,
        occurrence.ProviderId,
        occurrence.ModelId is null ? null : Redact(occurrence.ModelId),
        occurrence.IntegrationId,
        occurrence.ConnectionId,
        occurrence.Retryable,
        occurrence.Fingerprint,
        occurrence.FingerprintVersion,
        occurrence.Details?
            .ToDictionary(
                pair => pair.Key,
                pair => RedactValue(pair.Value),
                StringComparer.Ordinal),
        occurrence.ExceptionType);

    private static object? RedactValue(object? value) => value switch
    {
        string text => Redact(text),
        JsonElement element when element.ValueKind == JsonValueKind.String =>
            Redact(element.GetString() ?? string.Empty),
        _ => value,
    };

    private static string Redact(string text) =>
        SecretRedaction.Redact(text);

    private static IReadOnlyList<ErrorOccurrence> Merge(
        IReadOnlyList<ErrorOccurrence> local,
        IReadOnlyList<ErrorOccurrence> runtime)
    {
        var seen = new HashSet<string>(
            local.Select(item => item.OccurrenceId),
            StringComparer.Ordinal);
        var merged = new List<ErrorOccurrence>(local.Count + runtime.Count);
        merged.AddRange(local);
        foreach (var item in runtime)
        {
            if (seen.Add(item.OccurrenceId))
            {
                merged.Add(item);
            }
        }

        return merged
            .OrderByDescending(item => item.Timestamp)
            .ThenByDescending(item => item.OccurrenceId, StringComparer.Ordinal)
            .ToArray();
    }
}
