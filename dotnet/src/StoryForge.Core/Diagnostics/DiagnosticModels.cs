using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace StoryForge.Core.Diagnostics;

[JsonConverter(typeof(DiagnosticSeverityJsonConverter))]
public enum DiagnosticSeverity
{
    None = 0,
    Error,
    Warning,
    Debug,
}

[JsonConverter(typeof(DiagnosticCategoryJsonConverter))]
public enum DiagnosticCategory
{
    None = 0,
    Workflow,
    Validation,
    Inference,
    Provider,
    Integration,
    Configuration,
    Security,
    Storage,
    Host,
    Runtime,
}

[JsonConverter(typeof(DiagnosticSourceBoundaryJsonConverter))]
public enum DiagnosticSourceBoundary
{
    None = 0,
    HostApi,
    HostCli,
    HostConductor,
    HostPersistence,
    WorkflowRuntime,
    InferenceService,
    ProviderAdapter,
    IntegrationCatalog,
}

public sealed record DiagnosticExceptionInfo
{
    [JsonPropertyName("type")]
    public required string Type { get; init; }

    [JsonPropertyName("stack")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Stack { get; init; }
}

/// <summary>One structured diagnostic event for a log or an occurrence projection.</summary>
public sealed record DiagnosticEvent
{
    [JsonPropertyName("schema")]
    public string Schema { get; init; } = string.Empty;

    [JsonPropertyName("occurrence_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OccurrenceId { get; init; }

    [JsonPropertyName("timestamp")]
    [JsonConverter(typeof(UtcTimestampJsonConverter))]
    public DateTimeOffset Timestamp { get; init; }

    [JsonPropertyName("severity")]
    public DiagnosticSeverity Severity { get; init; }

    [JsonPropertyName("code")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Code { get; init; }

    [JsonPropertyName("category")]
    public DiagnosticCategory Category { get; init; }

    [JsonPropertyName("source_boundary")]
    public DiagnosticSourceBoundary SourceBoundary { get; init; }

    [JsonPropertyName("operation")]
    public string Operation { get; init; } = string.Empty;

    [JsonPropertyName("message")]
    public string Message { get; init; } = string.Empty;

    [JsonPropertyName("trace_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TraceId { get; init; }

    [JsonPropertyName("request_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RequestId { get; init; }

    [JsonPropertyName("parent_occurrence_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ParentOccurrenceId { get; init; }

    [JsonPropertyName("run_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RunId { get; init; }

    [JsonPropertyName("step_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StepId { get; init; }

    [JsonPropertyName("attempt")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Attempt { get; init; }

    [JsonPropertyName("project_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProjectId { get; init; }

    [JsonPropertyName("workflow_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WorkflowId { get; init; }

    [JsonPropertyName("workflow_version")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WorkflowVersion { get; init; }

    [JsonPropertyName("provider_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProviderId { get; init; }

    [JsonPropertyName("model_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ModelId { get; init; }

    [JsonPropertyName("integration_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? IntegrationId { get; init; }

    [JsonPropertyName("connection_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ConnectionId { get; init; }

    [JsonPropertyName("retryable")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Retryable { get; init; }

    [JsonPropertyName("fingerprint")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Fingerprint { get; init; }

    [JsonPropertyName("fingerprint_version")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FingerprintVersion { get; init; }

    [JsonPropertyName("details")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, object?>? Details { get; init; }

    [JsonPropertyName("exception")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DiagnosticExceptionInfo? Exception { get; init; }

    public void Validate() => DiagnosticContract.Validate(this);

    public ErrorOccurrence ToOccurrence(
        string? errorFamily = null,
        int? httpStatus = null,
        DiagnosticPathScrubber? paths = null) =>
        DiagnosticFactory.ToOccurrence(this, errorFamily, httpStatus, paths);

    public static DiagnosticEvent Create(
        DiagnosticSeverity severity,
        DiagnosticCategory category,
        DiagnosticSourceBoundary sourceBoundary,
        string operation,
        string message,
        string? code = null,
        string? occurrenceId = null,
        string? errorFamily = null,
        int? httpStatus = null,
        string? traceId = null,
        string? requestId = null,
        string? parentOccurrenceId = null,
        string? runId = null,
        string? stepId = null,
        int? attempt = null,
        string? projectId = null,
        string? workflowId = null,
        string? workflowVersion = null,
        string? providerId = null,
        string? modelId = null,
        string? integrationId = null,
        string? connectionId = null,
        bool? retryable = null,
        IReadOnlyDictionary<string, object?>? details = null,
        string? exceptionType = null,
        string? exceptionStack = null,
        DateTimeOffset? timestamp = null,
        DiagnosticPathScrubber? paths = null) =>
        DiagnosticFactory.CreateEvent(
            severity,
            category,
            sourceBoundary,
            operation,
            message,
            code,
            occurrenceId,
            errorFamily,
            httpStatus,
            traceId,
            requestId,
            parentOccurrenceId,
            runId,
            stepId,
            attempt,
            projectId,
            workflowId,
            workflowVersion,
            providerId,
            modelId,
            integrationId,
            connectionId,
            retryable,
            details,
            exceptionType,
            exceptionStack,
            timestamp,
            paths);
}

/// <summary>Durable warning or error occurrence. Debug is not representable.</summary>
public sealed record ErrorOccurrence
{
    [JsonPropertyName("schema")]
    public string Schema { get; init; } = string.Empty;

    [JsonPropertyName("occurrence_id")]
    public string OccurrenceId { get; init; } = string.Empty;

    [JsonPropertyName("timestamp")]
    [JsonConverter(typeof(UtcTimestampJsonConverter))]
    public DateTimeOffset Timestamp { get; init; }

    [JsonPropertyName("severity")]
    public DiagnosticSeverity Severity { get; init; }

    [JsonPropertyName("code")]
    public string Code { get; init; } = string.Empty;

    [JsonPropertyName("category")]
    public DiagnosticCategory Category { get; init; }

    [JsonPropertyName("source_boundary")]
    public DiagnosticSourceBoundary SourceBoundary { get; init; }

    [JsonPropertyName("operation")]
    public string Operation { get; init; } = string.Empty;

    [JsonPropertyName("message")]
    public string Message { get; init; } = string.Empty;

    [JsonPropertyName("trace_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TraceId { get; init; }

    [JsonPropertyName("request_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RequestId { get; init; }

    [JsonPropertyName("parent_occurrence_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ParentOccurrenceId { get; init; }

    [JsonPropertyName("run_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RunId { get; init; }

    [JsonPropertyName("step_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StepId { get; init; }

    [JsonPropertyName("attempt")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Attempt { get; init; }

    [JsonPropertyName("project_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProjectId { get; init; }

    [JsonPropertyName("workflow_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WorkflowId { get; init; }

    [JsonPropertyName("workflow_version")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WorkflowVersion { get; init; }

    [JsonPropertyName("provider_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProviderId { get; init; }

    [JsonPropertyName("model_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ModelId { get; init; }

    [JsonPropertyName("integration_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? IntegrationId { get; init; }

    [JsonPropertyName("connection_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ConnectionId { get; init; }

    [JsonPropertyName("retryable")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Retryable { get; init; }

    [JsonPropertyName("fingerprint")]
    public string Fingerprint { get; init; } = string.Empty;

    [JsonPropertyName("fingerprint_version")]
    public string FingerprintVersion { get; init; } = string.Empty;

    [JsonPropertyName("details")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, object?>? Details { get; init; }

    [JsonPropertyName("exception_type")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExceptionType { get; init; }

    public void Validate() => DiagnosticContract.Validate(this);
}

/// <summary>Narrow sink the conductor uses to emit occurrences.</summary>
public interface IDiagnosticSink
{
    void Record(ErrorOccurrence occurrence);
}

public sealed class DiagnosticSeverityJsonConverter : JsonConverter<DiagnosticSeverity>
{
    public override DiagnosticSeverity Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        var value = ReadString(ref reader);
        return value switch
        {
            "error" => DiagnosticSeverity.Error,
            "warning" => DiagnosticSeverity.Warning,
            "debug" => DiagnosticSeverity.Debug,
            _ => throw new JsonException($"Unknown diagnostic severity '{value}'."),
        };
    }

    public override void Write(
        Utf8JsonWriter writer,
        DiagnosticSeverity value,
        JsonSerializerOptions options) =>
        writer.WriteStringValue(DiagnosticContract.WireValue(value));

    internal static string ReadString(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException("Expected a JSON string.");
        }

        return reader.GetString()
            ?? throw new JsonException("Expected a non-null JSON string.");
    }
}

public sealed class DiagnosticCategoryJsonConverter : JsonConverter<DiagnosticCategory>
{
    public override DiagnosticCategory Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        var value = DiagnosticSeverityJsonConverter.ReadString(ref reader);
        foreach (var candidate in Enum.GetValues<DiagnosticCategory>())
        {
            if (candidate == DiagnosticCategory.None)
            {
                continue;
            }

            if (DiagnosticContract.WireValue(candidate) == value)
            {
                return candidate;
            }
        }

        throw new JsonException($"Unknown diagnostic category '{value}'.");
    }

    public override void Write(
        Utf8JsonWriter writer,
        DiagnosticCategory value,
        JsonSerializerOptions options) =>
        writer.WriteStringValue(DiagnosticContract.WireValue(value));
}

public sealed class UtcTimestampJsonConverter : JsonConverter<DateTimeOffset>
{
    private static readonly Regex OffsetDesignatorRegex = new(
        @"(?:[Zz]|[+-]\d{2}:\d{2})$",
        RegexOptions.CultureInvariant);

    public override DateTimeOffset Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException("Expected a timestamp string.");
        }

        var raw = reader.GetString()
            ?? throw new JsonException("Expected a non-null timestamp string.");
        if (!OffsetDesignatorRegex.IsMatch(raw))
        {
            throw new JsonException("timestamp must include a UTC offset.");
        }

        if (!DateTimeOffset.TryParse(
            raw,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var value))
        {
            throw new JsonException($"Invalid timestamp '{raw}'.");
        }

        if (value.Offset != TimeSpan.Zero)
        {
            throw new JsonException("timestamp must be UTC.");
        }

        return value;
    }

    public override void Write(
        Utf8JsonWriter writer,
        DateTimeOffset value,
        JsonSerializerOptions options) =>
        writer.WriteStringValue(
            value.ToUniversalTime().ToString(
                "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'",
                CultureInfo.InvariantCulture));
}

public sealed class DiagnosticSourceBoundaryJsonConverter
    : JsonConverter<DiagnosticSourceBoundary>
{
    public override DiagnosticSourceBoundary Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        var value = DiagnosticSeverityJsonConverter.ReadString(ref reader);
        foreach (var candidate in Enum.GetValues<DiagnosticSourceBoundary>())
        {
            if (candidate == DiagnosticSourceBoundary.None)
            {
                continue;
            }

            if (DiagnosticContract.WireValue(candidate) == value)
            {
                return candidate;
            }
        }

        throw new JsonException($"Unknown diagnostic source boundary '{value}'.");
    }

    public override void Write(
        Utf8JsonWriter writer,
        DiagnosticSourceBoundary value,
        JsonSerializerOptions options) =>
        writer.WriteStringValue(DiagnosticContract.WireValue(value));
}
