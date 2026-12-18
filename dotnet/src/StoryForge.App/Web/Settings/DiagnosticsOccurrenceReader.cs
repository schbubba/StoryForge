using System.Globalization;
using System.Net.Http.Headers;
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
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly WorkflowRunStore? _store;
    private readonly Uri? _runtimeBaseAddress;
    private readonly string? _bearerToken;
    private HttpClient? _http;
    private readonly bool _ownsHttp;

    public DiagnosticsOccurrenceReader(
        WorkflowRunStore? store,
        Uri? runtimeBaseAddress = null,
        string? bearerToken = null,
        HttpClient? httpClient = null)
    {
        _store = store;
        _runtimeBaseAddress = runtimeBaseAddress;
        _bearerToken = bearerToken;
        _http = httpClient;
        _ownsHttp = httpClient is null;
    }

    public async Task<DiagnosticOccurrenceListDto> QueryAsync(
        DiagnosticOccurrenceQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var limit = Math.Clamp(query.Limit <= 0 ? 50 : query.Limit, 1, 100);
        var offset = Math.Max(0, query.Offset);
        var wanted = Math.Max(offset + limit, limit);
        var fetchLimit = Math.Min(wanted, 10_000);
        var normalized = query with { Limit = fetchLimit, Offset = 0 };

        var local = _store is null
            ? new DiagnosticOccurrencePage
            {
                Items = [],
                Total = 0,
                Limit = fetchLimit,
                Offset = 0,
            }
            : _store.QueryDiagnosticOccurrences(normalized);
        var (runtime, runtimeTotal, unavailable) = await QueryRuntimeAsync(
                normalized,
                cancellationToken)
            .ConfigureAwait(false);
        var localItems = local.Items ?? [];
        var merged = Merge(localItems, runtime);
        var page = merged.Skip(offset).Take(limit).ToArray();
        var duplicateIds = runtime.Count(item =>
            localItems.Any(localItem => localItem.OccurrenceId == item.OccurrenceId));
        var total = Math.Max(
            offset + page.Length,
            local.Total + runtimeTotal - duplicateIds);
        return new DiagnosticOccurrenceListDto(
            page.Select(ToDto).ToArray(),
            total,
            limit,
            offset,
            unavailable);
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

        var runtime = await GetRuntimeAsync(occurrenceId, cancellationToken)
            .ConfigureAwait(false);
        return runtime is null ? null : ToDto(runtime);
    }

    public async Task<DiagnosticFingerprintListDto> FingerprintsAsync(
        DiagnosticOccurrenceQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var limit = Math.Clamp(query.Limit <= 0 ? 50 : query.Limit, 1, 100);
        var normalized = query with { Limit = limit };
        var local = _store is null
            ? []
            : _store.QueryDiagnosticFingerprintSummaries(normalized, limit: 100);
        var localIds = _store is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : _store.QueryDiagnosticOccurrenceIds(normalized);
        var runtimeQuery = normalized with { Limit = 50_000, Offset = 0 };
        var (runtime, _, unavailable) = await QueryRuntimeAsync(
                runtimeQuery,
                cancellationToken)
            .ConfigureAwait(false);

        var groups = new Dictionary<string, DiagnosticFingerprintSummary>(
            StringComparer.Ordinal);
        foreach (var summary in local)
        {
            groups[$"{summary.FingerprintVersion}:{summary.Fingerprint}"] = summary;
        }

        foreach (var group in runtime
                     .Where(item => !localIds.Contains(item.OccurrenceId))
                     .GroupBy(
                         item => $"{item.FingerprintVersion}:{item.Fingerprint}",
                         StringComparer.Ordinal))
        {
            var first = group.First();
            var count = group.Count();
            var firstSeen = group.Min(item => item.Timestamp);
            var lastSeen = group.Max(item => item.Timestamp);
            if (groups.TryGetValue(group.Key, out var existing))
            {
                groups[group.Key] = existing with
                {
                    Count = existing.Count + count,
                    FirstSeenAt = firstSeen < existing.FirstSeenAt
                        ? firstSeen
                        : existing.FirstSeenAt,
                    LastSeenAt = lastSeen > existing.LastSeenAt
                        ? lastSeen
                        : existing.LastSeenAt,
                };
            }
            else
            {
                groups[group.Key] = new DiagnosticFingerprintSummary
                {
                    Fingerprint = first.Fingerprint,
                    FingerprintVersion = first.FingerprintVersion,
                    Code = first.Code,
                    Severity = DiagnosticContract.WireValue(first.Severity),
                    Category = DiagnosticContract.WireValue(first.Category),
                    Message = first.Message,
                    Count = count,
                    FirstSeenAt = firstSeen,
                    LastSeenAt = lastSeen,
                };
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
        if (_ownsHttp)
        {
            _http?.Dispose();
        }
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

    private async Task<(
        IReadOnlyList<ErrorOccurrence> Items,
        int Total,
        bool Unavailable)> QueryRuntimeAsync(
        DiagnosticOccurrenceQuery query,
        CancellationToken cancellationToken)
    {
        if (_runtimeBaseAddress is null)
        {
            return ([], 0, false);
        }

        var client = Http();
        if (client is null)
        {
            return ([], 0, true);
        }

        var wanted = Math.Max(query.Limit, 0);
        if (wanted == 0)
        {
            return ([], 0, false);
        }

        var collected = new List<ErrorOccurrence>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var total = 0;
        var offset = 0;
        try
        {
            while (collected.Count < wanted)
            {
                var pageSize = Math.Min(100, wanted - collected.Count);
                using var request = new HttpRequestMessage(
                    HttpMethod.Get,
                    new Uri(
                        _runtimeBaseAddress,
                        "/v1/admin/diagnostics/occurrences"
                        + QueryString(query with { Limit = pageSize, Offset = offset })));
                AddBearer(request);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                using var response = await client
                    .SendAsync(request, timeout.Token)
                    .ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    return (collected, total > 0 ? total : collected.Count, true);
                }

                var body = await response.Content
                    .ReadAsStringAsync(timeout.Token)
                    .ConfigureAwait(false);
                using var document = JsonDocument.Parse(body);
                var root = document.RootElement;
                var itemsElement = root.ValueKind switch
                {
                    JsonValueKind.Array => root,
                    JsonValueKind.Object when root.TryGetProperty("items", out var itemsProperty) =>
                        itemsProperty,
                    JsonValueKind.Object when root.TryGetProperty("occurrences", out var occurrencesProperty) =>
                        occurrencesProperty,
                    _ => default,
                };
                if (itemsElement.ValueKind != JsonValueKind.Array)
                {
                    return (collected, total > 0 ? total : collected.Count, true);
                }

                var page = new List<ErrorOccurrence>();
                foreach (var element in itemsElement.EnumerateArray())
                {
                    if (TryParseOccurrence(element, out var occurrence)
                        && occurrence.Severity != DiagnosticSeverity.Debug)
                    {
                        page.Add(occurrence);
                    }
                }

                total = root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("total", out var totalElement)
                    && totalElement.ValueKind == JsonValueKind.Number
                    && totalElement.TryGetInt32(out var parsedTotal)
                        ? parsedTotal
                        : total + page.Count;
                foreach (var item in page)
                {
                    if (seen.Add(item.OccurrenceId))
                    {
                        collected.Add(item);
                    }
                }

                if (page.Count == 0)
                {
                    break;
                }

                offset += page.Count;
                if (total > 0 && offset >= total)
                {
                    break;
                }
            }

            return (collected, total, false);
        }
        catch (Exception exception) when (
            exception is HttpRequestException
            or TaskCanceledException
            or OperationCanceledException
            or JsonException
            or InvalidOperationException)
        {
            return (collected, total > 0 ? total : collected.Count, true);
        }
    }

    private async Task<ErrorOccurrence?> GetRuntimeAsync(
        string occurrenceId,
        CancellationToken cancellationToken)
    {
        if (_runtimeBaseAddress is null)
        {
            return null;
        }

        var client = Http();
        if (client is null)
        {
            return null;
        }

        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                new Uri(
                    _runtimeBaseAddress,
                    $"/v1/admin/diagnostics/occurrences/{Uri.EscapeDataString(occurrenceId)}"));
            AddBearer(request);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            using var response = await client
                .SendAsync(request, timeout.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var body = await response.Content
                .ReadAsStringAsync(timeout.Token)
                .ConfigureAwait(false);
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("occurrence", out var wrapped))
            {
                root = wrapped;
            }

            return TryParseOccurrence(root, out var occurrence)
                && occurrence.Severity != DiagnosticSeverity.Debug
                    ? occurrence
                    : null;
        }
        catch (Exception exception) when (
            exception is HttpRequestException
            or TaskCanceledException
            or OperationCanceledException
            or JsonException
            or InvalidOperationException)
        {
            return null;
        }
    }

    private HttpClient? Http()
    {
        if (_http is not null)
        {
            return _http;
        }

        if (_runtimeBaseAddress is null)
        {
            return null;
        }

        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        return _http;
    }

    private void AddBearer(HttpRequestMessage request)
    {
        if (!string.IsNullOrWhiteSpace(_bearerToken))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue(
                "Bearer",
                _bearerToken);
        }
    }

    private static string QueryString(DiagnosticOccurrenceQuery query)
    {
        var values = new List<KeyValuePair<string, string>>();
        Add(values, "since", FormatTime(query.Since));
        Add(values, "until", FormatTime(query.Until));
        Add(values, "severity", query.Severity);
        Add(values, "category", query.Category);
        Add(values, "boundary", query.Boundary);
        Add(values, "code", query.Code);
        Add(values, "operation", query.Operation);
        var workflow = string.IsNullOrWhiteSpace(query.WorkflowVersion)
            ? query.WorkflowId
            : $"{query.WorkflowId}@{query.WorkflowVersion}";
        Add(values, "workflow", workflow);
        Add(values, "run", query.RunId);
        Add(values, "step", query.StepId);
        Add(values, "attempt", query.Attempt?.ToString(CultureInfo.InvariantCulture));
        Add(values, "project", query.ProjectId);
        Add(values, "provider", query.ProviderId);
        Add(values, "integration", query.IntegrationId);
        Add(values, "connection", query.ConnectionId);
        Add(values, "fingerprint", query.Fingerprint);
        Add(values, "trace", query.TraceId);
        Add(values, "limit", query.Limit.ToString(CultureInfo.InvariantCulture));
        Add(values, "offset", query.Offset.ToString(CultureInfo.InvariantCulture));
        if (values.Count == 0)
        {
            return string.Empty;
        }

        return "?" + string.Join(
            '&',
            values.Select(pair =>
                $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}"));
    }

    private static void Add(
        ICollection<KeyValuePair<string, string>> values,
        string name,
        string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            values.Add(new(name, value));
        }
    }

    private static string? FormatTime(DateTimeOffset? value) =>
        value?.ToUniversalTime().ToString(
            "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'",
            CultureInfo.InvariantCulture);

    private static bool TryParseOccurrence(
        JsonElement element,
        out ErrorOccurrence occurrence)
    {
        occurrence = null!;
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<ErrorOccurrence>(
                element.GetRawText(),
                Json);
            if (parsed is not null && !string.IsNullOrWhiteSpace(parsed.OccurrenceId))
            {
                occurrence = parsed;
                return true;
            }
        }
        catch (JsonException)
        {
        }

        var occurrenceId = Text(element, "occurrence_id", "occurrenceId");
        if (string.IsNullOrWhiteSpace(occurrenceId))
        {
            return false;
        }

        var timestamp = DateTimeOffset.TryParse(
            Text(element, "timestamp"),
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsedTimestamp)
            ? parsedTimestamp.ToUniversalTime()
            : DateTimeOffset.UnixEpoch;
        var severity = ParseSeverity(Text(element, "severity"));
        var category = ParseCategory(Text(element, "category"));
        var boundary = ParseBoundary(Text(element, "source_boundary", "sourceBoundary"));
        occurrence = new ErrorOccurrence
        {
            Schema = Text(element, "schema") ?? DiagnosticContract.Schema,
            OccurrenceId = occurrenceId,
            Timestamp = timestamp,
            Severity = severity,
            Code = Text(element, "code") ?? string.Empty,
            Category = category,
            SourceBoundary = boundary,
            Operation = Text(element, "operation") ?? string.Empty,
            Message = Redact(Text(element, "message") ?? string.Empty),
            TraceId = Text(element, "trace_id", "traceId"),
            RequestId = Text(element, "request_id", "requestId"),
            ParentOccurrenceId = Text(
                element,
                "parent_occurrence_id",
                "parentOccurrenceId"),
            RunId = Text(element, "run_id", "runId"),
            StepId = Text(element, "step_id", "stepId"),
            Attempt = Int(element, "attempt"),
            ProjectId = Text(element, "project_id", "projectId"),
            WorkflowId = Text(element, "workflow_id", "workflowId"),
            WorkflowVersion = Text(element, "workflow_version", "workflowVersion"),
            ProviderId = Text(element, "provider_id", "providerId"),
            ModelId = Text(element, "model_id", "modelId"),
            IntegrationId = Text(element, "integration_id", "integrationId"),
            ConnectionId = Text(element, "connection_id", "connectionId"),
            Retryable = Bool(element, "retryable"),
            Fingerprint = Text(element, "fingerprint") ?? string.Empty,
            FingerprintVersion = Text(element, "fingerprint_version", "fingerprintVersion")
                ?? string.Empty,
            ExceptionType = Text(element, "exception_type", "exceptionType"),
        };
        return true;
    }

    private static string? Text(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (element.TryGetProperty(name, out var value)
                && value.ValueKind == JsonValueKind.String)
            {
                return value.GetString();
            }
        }

        return null;
    }

    private static int? Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var parsed)
            ? parsed
            : null;

    private static bool? Bool(JsonElement element, string name)
    {
        if (element.TryGetProperty(name, out var value))
        {
            if (value.ValueKind == JsonValueKind.True)
            {
                return true;
            }

            if (value.ValueKind == JsonValueKind.False)
            {
                return false;
            }
        }

        return null;
    }

    private static DiagnosticSeverity ParseSeverity(string? value) =>
        value?.ToLowerInvariant() switch
        {
            "error" => DiagnosticSeverity.Error,
            "warning" => DiagnosticSeverity.Warning,
            "debug" => DiagnosticSeverity.Debug,
            _ => DiagnosticSeverity.Error,
        };

    private static DiagnosticCategory ParseCategory(string? value)
    {
        foreach (var candidate in Enum.GetValues<DiagnosticCategory>())
        {
            if (candidate != DiagnosticCategory.None
                && DiagnosticContract.WireValue(candidate) == value)
            {
                return candidate;
            }
        }

        return DiagnosticCategory.Host;
    }

    private static DiagnosticSourceBoundary ParseBoundary(string? value)
    {
        foreach (var candidate in Enum.GetValues<DiagnosticSourceBoundary>())
        {
            if (candidate != DiagnosticSourceBoundary.None
                && DiagnosticContract.WireValue(candidate) == value)
            {
                return candidate;
            }
        }

        return DiagnosticSourceBoundary.HostApi;
    }
}
