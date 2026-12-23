using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using StoryForge.App.Security;
using StoryForge.Core.Diagnostics;

namespace StoryForge.App.Web.Settings;

/// <summary>
/// Calls the runtime admin diagnostics routes. It owns the runtime HTTP client,
/// bearer token, query formatting, page loops and runtime JSON parsing so the
/// host occurrence reader can focus on merging and presenting occurrences.
/// </summary>
internal sealed class DiagnosticsRuntimeClient : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly Uri? _runtimeBaseAddress;
    private readonly string? _bearerToken;
    private HttpClient? _http;
    private readonly bool _ownsHttp;

    public DiagnosticsRuntimeClient(
        Uri? runtimeBaseAddress,
        string? bearerToken = null,
        HttpClient? httpClient = null)
    {
        _runtimeBaseAddress = runtimeBaseAddress;
        _bearerToken = bearerToken;
        _http = httpClient;
        _ownsHttp = httpClient is null;
    }

    public async Task<(
        IReadOnlyList<ErrorOccurrence> Items,
        int Total,
        bool Unavailable)> QueryOccurrencesAsync(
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

    public async Task<(HashSet<string>? Ids, bool Unavailable)> QueryIdsAsync(
        DiagnosticOccurrenceQuery query,
        CancellationToken cancellationToken)
    {
        if (_runtimeBaseAddress is null)
        {
            return (null, false);
        }

        var client = Http();
        if (client is null)
        {
            return (null, true);
        }

        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                new Uri(
                    _runtimeBaseAddress,
                    "/v1/admin/diagnostics/occurrence-ids"
                    + QueryString(query, includePaging: false)));
            AddBearer(request);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            using var response = await client
                .SendAsync(request, timeout.Token)
                .ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return (null, false);
            }

            if (!response.IsSuccessStatusCode)
            {
                return (null, true);
            }

            var body = await response.Content
                .ReadAsStringAsync(timeout.Token)
                .ConfigureAwait(false);
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            var items = root.ValueKind switch
            {
                JsonValueKind.Array => root,
                JsonValueKind.Object when root.TryGetProperty("items", out var property) =>
                    property,
                JsonValueKind.Object when root.TryGetProperty("ids", out var idsProperty) =>
                    idsProperty,
                _ => default,
            };
            if (items.ValueKind != JsonValueKind.Array)
            {
                return (null, true);
            }

            var result = new HashSet<string>(StringComparer.Ordinal);
            foreach (var element in items.EnumerateArray())
            {
                if (element.ValueKind == JsonValueKind.String
                    && element.GetString() is { Length: > 0 } id)
                {
                    result.Add(id);
                }
            }

            return (result, false);
        }
        catch (Exception exception) when (
            exception is HttpRequestException
            or TaskCanceledException
            or OperationCanceledException
            or JsonException
            or InvalidOperationException)
        {
            return (null, true);
        }
    }

    public async Task<(
        IReadOnlyList<DiagnosticFingerprintSummary> Items,
        bool Unavailable)> QueryFingerprintsAsync(
        DiagnosticOccurrenceQuery query,
        IReadOnlyCollection<string> excludeIds,
        CancellationToken cancellationToken)
    {
        if (_runtimeBaseAddress is null)
        {
            return ([], false);
        }

        var client = Http();
        if (client is null)
        {
            return ([], true);
        }

        var body = new Dictionary<string, object?>();
        AddBody(body, "since", FormatTime(query.Since));
        AddBody(body, "until", FormatTime(query.Until));
        AddBody(body, "severity", query.Severity);
        AddBody(body, "category", query.Category);
        AddBody(body, "boundary", query.Boundary);
        AddBody(body, "code", query.Code);
        AddBody(body, "operation", query.Operation);
        AddBody(body, "run", query.RunId);
        AddBody(body, "step", query.StepId);
        AddBody(body, "attempt", query.Attempt?.ToString(CultureInfo.InvariantCulture));
        AddBody(body, "project", query.ProjectId);
        var workflow = string.IsNullOrWhiteSpace(query.WorkflowVersion)
            ? query.WorkflowId
            : $"{query.WorkflowId}@{query.WorkflowVersion}";
        AddBody(body, "workflow", workflow);
        AddBody(body, "provider", query.ProviderId);
        AddBody(body, "integration", query.IntegrationId);
        AddBody(body, "connection", query.ConnectionId);
        AddBody(body, "fingerprint", query.Fingerprint);
        AddBody(body, "trace", query.TraceId);
        body["limit"] = query.Limit;
        body["exclude_occurrence_ids"] = excludeIds.ToArray();
        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                new Uri(
                    _runtimeBaseAddress,
                    "/v1/admin/diagnostics/fingerprints/query"))
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(body, Json),
                    Encoding.UTF8,
                    "application/json"),
            };
            AddBearer(request);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            using var response = await client
                .SendAsync(request, timeout.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return ([], true);
            }

            var responseBody = await response.Content
                .ReadAsStringAsync(timeout.Token)
                .ConfigureAwait(false);
            using var document = JsonDocument.Parse(responseBody);
            var root = document.RootElement;
            var items = root.ValueKind == JsonValueKind.Array
                ? root
                : root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("items", out var property)
                        ? property
                        : default;
            if (items.ValueKind != JsonValueKind.Array)
            {
                return ([], true);
            }

            var result = new List<DiagnosticFingerprintSummary>();
            foreach (var element in items.EnumerateArray())
            {
                if (TryParseFingerprintSummary(element, out var summary))
                {
                    result.Add(summary);
                }
            }

            return (result, false);
        }
        catch (Exception exception) when (
            exception is HttpRequestException
            or TaskCanceledException
            or OperationCanceledException
            or JsonException
            or InvalidOperationException)
        {
            return ([], true);
        }
    }

    public async Task<ErrorOccurrence?> GetOccurrenceAsync(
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

    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http?.Dispose();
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

        _http = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
        })
        {
            Timeout = TimeSpan.FromSeconds(3),
        };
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

    private static string QueryString(
        DiagnosticOccurrenceQuery query,
        bool includePaging = true)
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
        if (includePaging)
        {
            Add(values, "limit", query.Limit.ToString(CultureInfo.InvariantCulture));
            Add(values, "offset", query.Offset.ToString(CultureInfo.InvariantCulture));
        }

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

    private static void AddBody(
        IDictionary<string, object?> values,
        string name,
        string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            values[name] = value;
        }
    }

    private static string? FormatTime(DateTimeOffset? value) =>
        value?.ToUniversalTime().ToString(
            "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'",
            CultureInfo.InvariantCulture);

    private static bool TryParseFingerprintSummary(
        JsonElement element,
        out DiagnosticFingerprintSummary summary)
    {
        summary = null!;
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var fingerprint = Text(element, "fingerprint");
        var version = Text(element, "fingerprint_version", "fingerprintVersion");
        if (string.IsNullOrWhiteSpace(fingerprint) || string.IsNullOrWhiteSpace(version))
        {
            return false;
        }

        summary = new DiagnosticFingerprintSummary
        {
            Fingerprint = fingerprint,
            FingerprintVersion = version,
            Code = Text(element, "code") ?? string.Empty,
            Severity = DiagnosticContract.WireValue(
                ParseSeverity(Text(element, "severity"))),
            Category = DiagnosticContract.WireValue(
                ParseCategory(Text(element, "category"))),
            Message = Text(element, "message") ?? string.Empty,
            Count = Int(element, "count") ?? 0,
            FirstSeenAt = ParseRuntimeTime(
                Text(element, "first_seen_at", "firstSeenAt")),
            LastSeenAt = ParseRuntimeTime(
                Text(element, "last_seen_at", "lastSeenAt")),
        };
        return true;
    }

    private static DateTimeOffset ParseRuntimeTime(string? value) =>
        DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed.ToUniversalTime()
            : DateTimeOffset.UnixEpoch;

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
            Message = SecretRedaction.Redact(Text(element, "message") ?? string.Empty),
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
