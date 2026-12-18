using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace StoryForge.Core.Diagnostics;

/// <summary>Constants, validation and JSON helpers for storyforge.diagnostic/v1.</summary>
public static class DiagnosticContract
{
    public const string Schema = "storyforge.diagnostic/v1";
    public const string FingerprintVersion = "v1";
    public const int MaxCodeLength = 128;
    public const int MaxMessageLength = 1000;
    public const int MaxIdentifierLength = 128;
    public const int MaxDetailStringLength = 256;
    public const int MaxDetailKeys = 16;
    public const int MaxDetailsJsonBytes = 4096;
    public const int MaxExceptionStackLength = 16000;

    public const string IdentifierPattern = @"^[A-Za-z0-9._:-]{1,128}$";
    public const string OccurrenceIdPattern = @"^occ_[a-z][a-z0-9]*_[A-Za-z0-9._-]{4,110}$";
    public const string CodePattern = @"^[A-Za-z0-9][A-Za-z0-9._:-]{0,127}$";
    public const string FingerprintPattern = @"^v1:[0-9a-f]{32}$";

    public static readonly IReadOnlySet<string> SafeDetailKeys = new HashSet<string>(
        StringComparer.Ordinal)
    {
        "attempt",
        "count",
        "error_family",
        "http_status",
        "limit",
        "limit_name",
        "retry_after_seconds",
        "setting",
        "status_code",
        "upstream_status",
    };

    private static readonly Regex IdentifierRegex = new(
        IdentifierPattern,
        RegexOptions.CultureInvariant);

    private static readonly Regex OccurrenceIdRegex = new(
        OccurrenceIdPattern,
        RegexOptions.CultureInvariant);

    private static readonly Regex CodeRegex = new(
        CodePattern,
        RegexOptions.CultureInvariant);

    private static readonly Regex FingerprintRegex = new(
        FingerprintPattern,
        RegexOptions.CultureInvariant);

    public static string WireValue(DiagnosticSeverity value) => value switch
    {
        DiagnosticSeverity.Error => "error",
        DiagnosticSeverity.Warning => "warning",
        DiagnosticSeverity.Debug => "debug",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string WireValue(DiagnosticCategory value) => value switch
    {
        DiagnosticCategory.Workflow => "workflow",
        DiagnosticCategory.Validation => "validation",
        DiagnosticCategory.Inference => "inference",
        DiagnosticCategory.Provider => "provider",
        DiagnosticCategory.Integration => "integration",
        DiagnosticCategory.Configuration => "configuration",
        DiagnosticCategory.Security => "security",
        DiagnosticCategory.Storage => "storage",
        DiagnosticCategory.Host => "host",
        DiagnosticCategory.Runtime => "runtime",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string WireValue(DiagnosticSourceBoundary value) => value switch
    {
        DiagnosticSourceBoundary.HostApi => "host.api",
        DiagnosticSourceBoundary.HostCli => "host.cli",
        DiagnosticSourceBoundary.HostConductor => "host.conductor",
        DiagnosticSourceBoundary.HostPersistence => "host.persistence",
        DiagnosticSourceBoundary.WorkflowRuntime => "workflow.runtime",
        DiagnosticSourceBoundary.InferenceService => "inference.service",
        DiagnosticSourceBoundary.ProviderAdapter => "provider.adapter",
        DiagnosticSourceBoundary.IntegrationCatalog => "integration.catalog",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static void Validate(DiagnosticEvent diagnosticEvent)
    {
        ArgumentNullException.ThrowIfNull(diagnosticEvent);
        Require(diagnosticEvent.Schema == Schema, "schema must be '" + Schema + "'.");
        ValidateTimestamp(diagnosticEvent.Timestamp);
        Require(
            diagnosticEvent.Severity != DiagnosticSeverity.None &&
            Enum.IsDefined(diagnosticEvent.Severity),
            "severity is not a known value.");
        Require(
            diagnosticEvent.Category != DiagnosticCategory.None &&
            Enum.IsDefined(diagnosticEvent.Category),
            "category is not a known value.");
        Require(
            diagnosticEvent.SourceBoundary != DiagnosticSourceBoundary.None &&
            Enum.IsDefined(diagnosticEvent.SourceBoundary),
            "source_boundary is not a known value.");
        ValidateCodeLike(diagnosticEvent.Operation, "operation", required: true);
        ValidateText(diagnosticEvent.Message, "message", MaxMessageLength);

        if (diagnosticEvent.Code is not null)
        {
            ValidateCodeLike(diagnosticEvent.Code, "code", required: true);
        }

        if (diagnosticEvent.OccurrenceId is not null)
        {
            ValidateOccurrenceId(diagnosticEvent.OccurrenceId, "occurrence_id");
        }

        ValidateIdentifier(diagnosticEvent.TraceId, "trace_id");
        ValidateIdentifier(diagnosticEvent.RequestId, "request_id");
        if (diagnosticEvent.ParentOccurrenceId is not null)
        {
            ValidateOccurrenceId(
                diagnosticEvent.ParentOccurrenceId,
                "parent_occurrence_id");
        }

        ValidateOptionalContextId(diagnosticEvent.RunId, "run_id");
        ValidateOptionalContextId(diagnosticEvent.StepId, "step_id");
        ValidateOptionalContextId(diagnosticEvent.ProjectId, "project_id");
        ValidateOptionalContextId(diagnosticEvent.WorkflowId, "workflow_id");
        ValidateOptionalContextId(diagnosticEvent.WorkflowVersion, "workflow_version");
        ValidateOptionalContextId(diagnosticEvent.ProviderId, "provider_id");
        ValidateOptionalContextId(diagnosticEvent.ModelId, "model_id");
        ValidateOptionalContextId(diagnosticEvent.IntegrationId, "integration_id");
        ValidateOptionalContextId(diagnosticEvent.ConnectionId, "connection_id");
        if (diagnosticEvent.Attempt is < 0)
        {
            throw new ArgumentException("attempt must be zero or greater.", "attempt");
        }

        if (diagnosticEvent.Fingerprint is not null &&
            !FingerprintRegex.IsMatch(diagnosticEvent.Fingerprint))
        {
            throw new ArgumentException(
                "fingerprint must match v1: plus 32 lowercase hex characters.",
                "fingerprint");
        }

        if (diagnosticEvent.FingerprintVersion is not null &&
            diagnosticEvent.FingerprintVersion != FingerprintVersion)
        {
            throw new ArgumentException(
                "fingerprint_version must be 'v1'.",
                "fingerprint_version");
        }

        ValidateDetails(diagnosticEvent.Details);

        if (diagnosticEvent.Exception is not null)
        {
            ValidateText(
                diagnosticEvent.Exception.Type,
                "exception.type",
                MaxCodeLength);
            if (diagnosticEvent.Exception.Stack is not null &&
                RuneCount(diagnosticEvent.Exception.Stack) > MaxExceptionStackLength)
            {
                throw new ArgumentException(
                    $"exception.stack must be at most {MaxExceptionStackLength} characters.",
                    "exception.stack");
            }
        }

        if (diagnosticEvent.Severity == DiagnosticSeverity.Warning &&
            diagnosticEvent.Exception is not null)
        {
            throw new ArgumentException(
                "exception details are only valid for error or debug events.",
                "exception");
        }

        if (diagnosticEvent.Severity != DiagnosticSeverity.Debug)
        {
            Require(
                diagnosticEvent.OccurrenceId is not null,
                "warning/error events require occurrence_id.");
            Require(
                diagnosticEvent.Code is not null,
                "warning/error events require code.");
            Require(
                diagnosticEvent.Fingerprint is not null &&
                diagnosticEvent.FingerprintVersion is not null,
                "warning/error events require fingerprint and version.");
        }
    }

    public static void Validate(ErrorOccurrence occurrence)
    {
        ArgumentNullException.ThrowIfNull(occurrence);
        Require(occurrence.Schema == Schema, "schema must be '" + Schema + "'.");
        ValidateTimestamp(occurrence.Timestamp);
        Require(
            occurrence.Severity is DiagnosticSeverity.Error
                or DiagnosticSeverity.Warning,
            "debug events cannot become durable occurrences.");
        Require(
            occurrence.Category != DiagnosticCategory.None &&
            Enum.IsDefined(occurrence.Category),
            "category is not a known value.");
        Require(
            occurrence.SourceBoundary != DiagnosticSourceBoundary.None &&
            Enum.IsDefined(occurrence.SourceBoundary),
            "source_boundary is not a known value.");
        ValidateOccurrenceId(occurrence.OccurrenceId, "occurrence_id");
        ValidateCodeLike(occurrence.Code, "code", required: true);
        ValidateCodeLike(occurrence.Operation, "operation", required: true);
        ValidateText(occurrence.Message, "message", MaxMessageLength);
        ValidateIdentifier(occurrence.TraceId, "trace_id");
        ValidateIdentifier(occurrence.RequestId, "request_id");
        if (occurrence.ParentOccurrenceId is not null)
        {
            ValidateOccurrenceId(
                occurrence.ParentOccurrenceId,
                "parent_occurrence_id");
        }

        ValidateOptionalContextId(occurrence.RunId, "run_id");
        ValidateOptionalContextId(occurrence.StepId, "step_id");
        ValidateOptionalContextId(occurrence.ProjectId, "project_id");
        ValidateOptionalContextId(occurrence.WorkflowId, "workflow_id");
        ValidateOptionalContextId(occurrence.WorkflowVersion, "workflow_version");
        ValidateOptionalContextId(occurrence.ProviderId, "provider_id");
        ValidateOptionalContextId(occurrence.ModelId, "model_id");
        ValidateOptionalContextId(occurrence.IntegrationId, "integration_id");
        ValidateOptionalContextId(occurrence.ConnectionId, "connection_id");
        if (occurrence.Attempt is < 0)
        {
            throw new ArgumentException("attempt must be zero or greater.", "attempt");
        }

        if (!FingerprintRegex.IsMatch(occurrence.Fingerprint))
        {
            throw new ArgumentException(
                "fingerprint must match v1: plus 32 lowercase hex characters.",
                "fingerprint");
        }

        Require(
            occurrence.FingerprintVersion == FingerprintVersion,
            "fingerprint_version must be 'v1'.");
        ValidateDetails(occurrence.Details);
        if (occurrence.ExceptionType is not null)
        {
            ValidateText(
                occurrence.ExceptionType,
                "exception_type",
                MaxCodeLength);
        }
    }

    public static bool IsIdentifier(string? value) =>
        value is not null && IdentifierRegex.IsMatch(value);

    public static bool IsOccurrenceId(string? value) =>
        value is not null && OccurrenceIdRegex.IsMatch(value);

    internal static int RuneCount(string value) => value.EnumerateRunes().Count();

    private static void ValidateTimestamp(DateTimeOffset timestamp)
    {
        Require(timestamp != default, "timestamp is required.");
        Require(timestamp.Offset == TimeSpan.Zero, "timestamp must be UTC.");
    }

    private static void ValidateText(string? value, string name, int maxLength)
    {
        Require(!string.IsNullOrEmpty(value), name + " is required.");
        if (RuneCount(value!) > maxLength)
        {
            throw new ArgumentException(
                $"{name} must be at most {maxLength} characters.",
                name);
        }
    }

    private static void ValidateCodeLike(string? value, string name, bool required)
    {
        if (value is null)
        {
            Require(!required, name + " is required.");
            return;
        }

        if (!CodeRegex.IsMatch(value))
        {
            throw new ArgumentException(
                name + " must be 1 to 128 ASCII identifier characters.",
                name);
        }
    }

    private static void ValidateIdentifier(string? value, string name)
    {
        if (value is null)
        {
            return;
        }

        if (!IdentifierRegex.IsMatch(value))
        {
            throw new ArgumentException(
                name + " must match [A-Za-z0-9._:-]{1,128}.",
                name);
        }
    }

    private static void ValidateOccurrenceId(string? value, string name)
    {
        if (value is null || !OccurrenceIdRegex.IsMatch(value))
        {
            throw new ArgumentException(
                name + " must be a valid occurrence id.",
                name);
        }
    }

    private static void ValidateOptionalContextId(string? value, string name)
    {
        if (value is null)
        {
            return;
        }

        var length = RuneCount(value);
        if (length is < 1 or > MaxIdentifierLength)
        {
            throw new ArgumentException(
                $"{name} must be 1 to {MaxIdentifierLength} characters.",
                name);
        }
    }

    private static void ValidateDetails(Dictionary<string, object?>? details)
    {
        if (details is null)
        {
            return;
        }

        if (details.Count > MaxDetailKeys)
        {
            throw new ArgumentException(
                $"details must contain at most {MaxDetailKeys} keys.",
                "details");
        }

        foreach (var (key, value) in details)
        {
            if (!SafeDetailKeys.Contains(key))
            {
                throw new ArgumentException(
                    $"details key '{key}' is not allowlisted.",
                    "details");
            }

            ValidateDetailValue(key, value);
        }
    }

    private static void ValidateDetailValue(string key, object? value)
    {
        switch (value)
        {
            case null:
            case bool:
            case sbyte:
            case byte:
            case short:
            case ushort:
            case int:
            case uint:
            case long:
            case ulong:
            case float:
            case double:
            case decimal:
                return;
            case string text:
                if (RuneCount(text) > MaxDetailStringLength)
                {
                    throw new ArgumentException(
                        $"details['{key}'] must be at most {MaxDetailStringLength} characters.",
                        "details");
                }

                return;
            case JsonElement element:
                if (element.ValueKind is JsonValueKind.Null
                    or JsonValueKind.True
                    or JsonValueKind.False
                    or JsonValueKind.Number)
                {
                    return;
                }

                if (element.ValueKind == JsonValueKind.String &&
                    RuneCount(element.GetString() ?? string.Empty) <= MaxDetailStringLength)
                {
                    return;
                }

                throw new ArgumentException(
                    $"details['{key}'] must be a bounded scalar value.",
                    "details");
            default:
                throw new ArgumentException(
                    $"details['{key}'] must be a scalar value.",
                    "details");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new ArgumentException(message);
        }
    }
}

public static class DiagnosticJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static DiagnosticEvent ParseEvent(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        var diagnosticEvent = JsonSerializer.Deserialize<DiagnosticEvent>(json, Options)
            ?? throw new InvalidDataException("Diagnostic event JSON is null.");
        diagnosticEvent.Validate();
        return diagnosticEvent;
    }

    public static ErrorOccurrence ParseOccurrence(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        var occurrence = JsonSerializer.Deserialize<ErrorOccurrence>(json, Options)
            ?? throw new InvalidDataException("Error occurrence JSON is null.");
        occurrence.Validate();
        return occurrence;
    }

    public static string SerializeEvent(DiagnosticEvent diagnosticEvent) =>
        JsonSerializer.Serialize(diagnosticEvent, Options);

    public static string SerializeOccurrence(ErrorOccurrence occurrence) =>
        JsonSerializer.Serialize(occurrence, Options);
}
