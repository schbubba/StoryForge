using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using StoryForge.App.Security;
using StoryForge.Core.Diagnostics;
using StoryForge.Core.Workflows;

namespace StoryForge.App.Workflows;

/// <summary>
/// Sends one resolved step to the Python workflow runtime. The runtime owns
/// prompt rendering, media calls and rendering; this client only transports the
/// request and maps the result.
/// </summary>
public sealed class WorkflowStepRuntimeClient
    : IWorkflowStepRuntime, IWorkflowArtifactStager, IWorkflowArtifactReader,
      IWorkflowRuntimeCompatibility, IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsClient;
    private readonly string? _bearerToken;

    public WorkflowStepRuntimeClient(
        Uri baseAddress,
        string? bearerToken = null,
        TimeSpan? timeout = null,
        HttpClient? httpClient = null)
    {
        ArgumentNullException.ThrowIfNull(baseAddress);

        _http = httpClient ?? new HttpClient(new HttpClientHandler
        {
            // Redirects could re-send the bearer token or prompt body to another host.
            AllowAutoRedirect = false,
        });
        _ownsClient = httpClient is null;
        _http.BaseAddress = baseAddress;
        _http.Timeout = timeout ?? TimeSpan.FromMinutes(20);
        _bearerToken = string.IsNullOrWhiteSpace(bearerToken) ? null : bearerToken;
    }

    public async Task<WorkflowRuntimeCompatibilityResult> CheckCompatibilityAsync(
        CancellationToken cancellationToken = default)
    {
        var health = await RuntimeHealthProbe
            .ProbeAsync(_http.BaseAddress!, bearerToken: null, _http, cancellationToken)
            .ConfigureAwait(false);
        if (!health.Compatible)
        {
            return new WorkflowRuntimeCompatibilityResult(
                false,
                health.Detail ?? health.State);
        }

        if (!health.Healthy)
        {
            return new WorkflowRuntimeCompatibilityResult(
                false,
                health.StatusCode is not null
                    ? $"the runtime health route answered {health.StatusCode}"
                    : health.Detail ?? health.State);
        }

        return new WorkflowRuntimeCompatibilityResult(true, null);
    }

    public async Task<WorkflowStepResponse> ExecuteAsync(
        WorkflowStepRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var traceId = NormalizeTraceId(request.TraceId)
            ?? NormalizeTraceId(HostTraceContext.Current)
            ?? Guid.NewGuid().ToString("N");
        var body = new JsonObject
        {
            ["run_id"] = request.RunId,
            ["workflow_id"] = request.WorkflowId,
            ["workflow_version"] = request.WorkflowVersion,
            ["step_id"] = request.StepId,
            ["type_id"] = request.TypeId,
            ["type_version"] = request.TypeVersion,
            ["configuration"] = new JsonObject(
                request.Configuration.Select(pair =>
                    KeyValuePair.Create<string, JsonNode?>(pair.Key, JsonValue.Create(pair.Value)))),
            ["inputs"] = new JsonObject(
                request.Inputs.Select(pair =>
                    KeyValuePair.Create(pair.Key, pair.Value?.DeepClone()))),
            ["output_name"] = request.OutputName,
        };
        if (request.Provider is not null)
        {
            body["provider"] = request.Provider;
        }

        if (request.Model is not null)
        {
            body["model"] = request.Model;
        }

        if (request.Feedback is not null)
        {
            body["feedback"] = FeedbackJson(request.Feedback);
        }

        if (request.ServiceKind is not null)
        {
            body["service_kind"] = request.ServiceKind;
        }

        if (request.Operation is not null)
        {
            body["operation"] = request.Operation;
        }

        if (request.ConnectionId is not null)
        {
            body["connection_id"] = request.ConnectionId;
        }

        if (request.CapabilityToken is not null)
        {
            body["capability_token"] = request.CapabilityToken;
        }

        if (request.Attempt is not null)
        {
            body["attempt"] = request.Attempt.Value;
        }

        if (request.ProjectId is not null)
        {
            body["project_id"] = request.ProjectId;
        }

        if (request.OutputSchema is not null)
        {
            body["output_schema"] = request.OutputSchema.DeepClone();
        }

        body["trace_id"] = traceId;
        HttpResponseMessage response;
        try
        {
            using var message = new HttpRequestMessage(
                HttpMethod.Post,
                "/v1/workflow/steps/execute")
            {
                Content = JsonContent.Create(body),
            };
            message.Headers.TryAddWithoutValidation("X-Request-Id", traceId);
            ApplyAuth(message);
            response = await _http
                .SendAsync(message, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (TaskCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller's token fired. Keep cancellation observable so a step
            // timeout is not reported as a generic runtime failure.
            throw;
        }
        catch (TaskCanceledException)
        {
            return Failed(
                request,
                traceId,
                "The workflow runtime did not answer before the step timeout.",
                "host.runtime-timeout",
                retryable: true);
        }
        catch (HttpRequestException exception)
        {
            return Failed(
                request,
                traceId,
                $"The workflow runtime could not be reached: {exception.Message}",
                "host.runtime-unreachable",
                retryable: true);
        }

        using (response)
        {
            var content = await response.Content
                .ReadAsStringAsync(cancellationToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var diagnostics = ParseDiagnosticEvents(content);
                var detail = ExtractErrorText(content);
                var message = $"The workflow runtime returned HTTP {(int)response.StatusCode}: "
                    + Shorten(SecretRedaction.Redact(detail));
                if (diagnostics.Count > 0)
                {
                    return new WorkflowStepResponse(
                        "failed",
                        new Dictionary<string, JsonNode?>(StringComparer.Ordinal),
                        [message],
                        DiagnosticEvents: diagnostics);
                }

                return Failed(
                    request,
                    traceId,
                    message,
                    "host.runtime-invalid-response",
                    httpStatus: (int)response.StatusCode);
            }

            try
            {
                using var document = JsonDocument.Parse(content);
                var root = document.RootElement;
                var status = root.TryGetProperty("status", out var statusElement)
                    ? statusElement.GetString() ?? "failed"
                    : "failed";
                var outputs = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
                if (root.TryGetProperty("outputs", out var outputsElement)
                    && outputsElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var property in outputsElement.EnumerateObject())
                    {
                        outputs[property.Name] = JsonNode.Parse(property.Value.GetRawText());
                    }
                }

                var diagnostics = root.TryGetProperty("diagnostics", out var diagnosticElement)
                    && diagnosticElement.ValueKind == JsonValueKind.Array
                    ? diagnosticElement.EnumerateArray()
                        .Select(item => item.GetString() ?? string.Empty)
                        .Where(item => item.Length > 0)
                        .ToArray()
                    : [];
                var diagnosticEvents = ParseDiagnosticEvents(root);

                var evaluation = root.TryGetProperty("evaluation", out var evaluationElement)
                    && evaluationElement.ValueKind == JsonValueKind.Object
                    ? ParseEvaluation(evaluationElement)
                    : null;
                return new WorkflowStepResponse(
                    status,
                    outputs,
                    diagnostics,
                    root.TryGetProperty("provider", out var provider) ? provider.GetString() : null,
                    root.TryGetProperty("model", out var model) ? model.GetString() : null,
                    root.TryGetProperty("request_id", out var requestId) ? requestId.GetString() : null,
                    evaluation,
                    diagnosticEvents.Count == 0 ? null : diagnosticEvents);
            }
            catch (JsonException exception)
            {
                return Failed(
                    request,
                    traceId,
                    $"The workflow runtime returned invalid JSON: {exception.Message}",
                    "host.runtime-invalid-response");
            }
        }
    }

    public async Task<WorkflowStagedArtifact> StageAsync(
        byte[] content,
        string mediaType,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaType);
        if (content.Length == 0)
        {
            throw new ArgumentException("The upload is empty.", nameof(content));
        }

        var requestedMediaType = mediaType.Trim();
        using var body = new ByteArrayContent(content);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        var path = "/v1/workflow/artifacts?media_type="
            + Uri.EscapeDataString(requestedMediaType);
        HttpResponseMessage response;
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, path)
            {
                Content = body,
            };
            ApplyAuth(message);
            response = await _http
                .SendAsync(message, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (TaskCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is HttpRequestException or TaskCanceledException)
        {
            throw new WorkflowArtifactStagingException(
                503,
                "The workflow runtime could not be reached to store the upload.");
        }

        using (response)
        {
            string text;
            try
            {
                text = await response.Content
                    .ReadAsStringAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (TaskCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (
                exception is HttpRequestException or TaskCanceledException)
            {
                throw new WorkflowArtifactStagingException(
                    502,
                    "The workflow runtime did not return the stored upload.");
            }

            if (response.StatusCode == HttpStatusCode.RequestEntityTooLarge)
            {
                throw new WorkflowArtifactStagingException(
                    413,
                    "The upload is larger than the workflow runtime accepts.");
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new WorkflowArtifactStagingException(
                    502,
                    "The workflow runtime refused to store the upload.");
            }

            string? artifactId;
            string? sha256;
            string? returnedMedia;
            string? relativePath;
            long byteLength;
            try
            {
                using var document = JsonDocument.Parse(text);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    throw new JsonException("Expected an object.");
                }

                artifactId = StringProperty(root, "artifact_id");
                sha256 = StringProperty(root, "sha256");
                returnedMedia = StringProperty(root, "media_type");
                relativePath = StringProperty(root, "path");
                if (!root.TryGetProperty("byte_length", out var lengthElement)
                    || lengthElement.ValueKind != JsonValueKind.Number
                    || !lengthElement.TryGetInt64(out byteLength))
                {
                    throw new JsonException("Missing byte_length.");
                }
            }
            catch (JsonException)
            {
                throw new WorkflowArtifactStagingException(
                    502,
                    "The workflow runtime returned an invalid artifact reference.");
            }

            var expected = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
            if (!string.Equals(artifactId, expected, StringComparison.Ordinal)
                || !string.Equals(sha256, expected, StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(returnedMedia)
                || !returnedMedia.Contains('/')
                || !string.Equals(
                    returnedMedia,
                    requestedMediaType,
                    StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(relativePath)
                || Path.IsPathRooted(relativePath)
                || relativePath is "." or ".."
                || relativePath.Contains('/')
                || relativePath.Contains('\\')
                || byteLength != content.Length)
            {
                throw new WorkflowArtifactStagingException(
                    502,
                    "The workflow runtime returned an invalid artifact reference.");
            }

            return new WorkflowStagedArtifact(
                artifactId!,
                sha256!,
                requestedMediaType.ToLowerInvariant(),
                relativePath,
                byteLength);
        }
    }

    public async Task<WorkflowArtifactContent> ReadAsync(
        string artifactId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(artifactId)
            || artifactId.Length != 64
            || !artifactId.All(IsLowerHex))
        {
            throw new WorkflowArtifactReadException(
                "The workflow artifact id is invalid.");
        }

        HttpResponseMessage response;
        try
        {
            using var message = new HttpRequestMessage(
                HttpMethod.Get,
                $"/v1/workflow/artifacts/{artifactId}");
            ApplyAuth(message);
            response = await _http
                .SendAsync(
                    message,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            throw new WorkflowArtifactReadException(
                "The workflow runtime could not be reached to read the artifact.");
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                throw new WorkflowArtifactReadException(
                    "The workflow runtime could not provide the artifact.");
            }

            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (string.IsNullOrWhiteSpace(mediaType))
            {
                throw new WorkflowArtifactReadException(
                    "The workflow runtime returned an invalid artifact.");
            }

            byte[] bytes;
            try
            {
                bytes = await response.Content
                    .ReadAsByteArrayAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                throw new WorkflowArtifactReadException(
                    "The workflow runtime did not return the artifact.");
            }

            return new WorkflowArtifactContent(bytes, mediaType.Trim().ToLowerInvariant());
        }
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _http.Dispose();
        }
    }

    private void ApplyAuth(HttpRequestMessage request)
    {
        if (_bearerToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue(
                "Bearer",
                _bearerToken);
        }
    }

    private static bool IsLowerHex(char character) =>
        character is >= '0' and <= '9' or >= 'a' and <= 'f';

    private static string? StringProperty(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static JsonObject FeedbackJson(WorkflowEvaluationFeedback feedback) =>
        new()
        {
            ["evaluation_step_id"] = feedback.EvaluationStepId,
            ["attempt"] = feedback.Attempt,
            ["passed"] = feedback.Passed,
            ["summary"] = feedback.Summary,
            ["conditions"] = new JsonArray(
                feedback.Conditions.Select(ConditionJson).ToArray<JsonNode?>()),
        };

    private static JsonObject ConditionJson(WorkflowEvaluationConditionResult condition) =>
        new()
        {
            ["id"] = condition.Id,
            ["field"] = condition.Field,
            ["operator"] = condition.Operator,
            ["expected"] = condition.Expected?.DeepClone(),
            ["actual"] = condition.Actual?.DeepClone(),
            ["passed"] = condition.Passed,
            ["explanation"] = condition.Explanation,
        };

    private static WorkflowEvaluationResult ParseEvaluation(JsonElement element)
    {
        var conditions = new List<WorkflowEvaluationConditionResult>();
        if (element.TryGetProperty("conditions", out var items)
            && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                conditions.Add(new WorkflowEvaluationConditionResult(
                    Text(item, "id"),
                    Text(item, "field"),
                    Text(item, "operator"),
                    Node(item, "expected"),
                    Node(item, "actual"),
                    item.TryGetProperty("passed", out var passed)
                        && passed.ValueKind is JsonValueKind.True or JsonValueKind.False
                        && passed.GetBoolean(),
                    Text(item, "explanation")));
            }
        }

        return new WorkflowEvaluationResult(
            element.TryGetProperty("method", out var method) ? method.GetString() ?? "deterministic" : "deterministic",
            element.TryGetProperty("passed", out var resultPassed)
                && resultPassed.ValueKind is JsonValueKind.True or JsonValueKind.False
                && resultPassed.GetBoolean(),
            Text(element, "summary"),
            conditions);
    }

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static JsonNode? Node(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null
            ? JsonNode.Parse(value.GetRawText())
            : null;

    private static WorkflowStepResponse Failed(
        WorkflowStepRequest request,
        string traceId,
        string diagnostic,
        string code,
        bool retryable = false,
        int? httpStatus = null)
    {
        var details = httpStatus is null
            ? null
            : new Dictionary<string, object?>
            {
                ["http_status"] = httpStatus.Value,
            };
        var diagnosticEvent = DiagnosticFactory.CreateEvent(
            DiagnosticSeverity.Error,
            DiagnosticCategory.Inference,
            DiagnosticSourceBoundary.HostConductor,
            "workflow.step.execute",
            SecretRedaction.Redact(diagnostic),
            code: code,
            errorFamily: code,
            httpStatus: httpStatus,
            traceId: traceId,
            runId: request.RunId,
            stepId: request.StepId,
            attempt: request.Attempt,
            projectId: request.ProjectId,
            workflowId: request.WorkflowId,
            workflowVersion: request.WorkflowVersion,
            providerId: request.Provider,
            modelId: request.Model,
            retryable: retryable,
            details: details);
        return new WorkflowStepResponse(
            "failed",
            new Dictionary<string, JsonNode?>(StringComparer.Ordinal),
            [SecretRedaction.Redact(diagnostic)],
            DiagnosticEvents: [diagnosticEvent]);
    }

    private static List<DiagnosticEvent> ParseDiagnosticEvents(string content)
    {
        try
        {
            using var document = JsonDocument.Parse(content);
            return ParseDiagnosticEvents(document.RootElement);
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static List<DiagnosticEvent> ParseDiagnosticEvents(JsonElement root)
    {
        var events = new List<DiagnosticEvent>();
        if (root.ValueKind != JsonValueKind.Object)
        {
            return events;
        }

        JsonElement array;
        if (!root.TryGetProperty("diagnostic_events", out array)
            && !root.TryGetProperty("diagnosticEvents", out array))
        {
            return events;
        }

        if (array.ValueKind != JsonValueKind.Array)
        {
            return events;
        }

        foreach (var item in array.EnumerateArray())
        {
            try
            {
                var parsed = item.Deserialize<DiagnosticEvent>();
                if (parsed is not null
                    && parsed.Severity != DiagnosticSeverity.Debug
                    && !string.IsNullOrWhiteSpace(parsed.OccurrenceId))
                {
                    events.Add(parsed);
                }
            }
            catch (JsonException)
            {
                // Ignore a malformed optional record; string diagnostics remain.
            }
        }

        return events;
    }

    private static string ExtractErrorText(string content)
    {
        try
        {
            using var document = JsonDocument.Parse(content);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                foreach (var name in new[] { "error", "detail", "message", "title" })
                {
                    if (root.TryGetProperty(name, out var value)
                        && value.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(value.GetString()))
                    {
                        return value.GetString()!;
                    }
                }
            }
        }
        catch (JsonException)
        {
        }

        return content;
    }

    private static string? NormalizeTraceId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128)
        {
            return null;
        }

        foreach (var character in value)
        {
            if (!(char.IsAsciiLetterOrDigit(character)
                || character is '.' or '_' or '-' or ':'))
            {
                return null;
            }
        }

        return value;
    }

    private static string Shorten(string content) =>
        content.Length <= 300 ? content : content[..300] + "...";
}
