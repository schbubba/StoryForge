using System.Text.Json;
using System.Text.RegularExpressions;

namespace StoryForge.Core.Diagnostics;

public static class DiagnosticFactory
{
    private static readonly Regex PrefixRegex = new(
        @"^[a-z][a-z0-9]*$",
        RegexOptions.CultureInvariant);

    public static string NewOccurrenceId(string prefix = "host")
    {
        ArgumentNullException.ThrowIfNull(prefix);
        if (!PrefixRegex.IsMatch(prefix))
        {
            throw new ArgumentException(
                "occurrence id prefix must be lowercase ASCII letters/digits.",
                nameof(prefix));
        }

        return $"occ_{prefix}_{Guid.NewGuid():N}";
    }

    public static string NewOccurrenceId(DiagnosticSourceBoundary sourceBoundary) =>
        NewOccurrenceId(
            DiagnosticContract.WireValue(sourceBoundary).StartsWith(
                "host.",
                StringComparison.Ordinal)
                ? "host"
                : "rt");

    public static DiagnosticEvent CreateEvent(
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
        DiagnosticPathScrubber? paths = null)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(message);

        if (severity != DiagnosticSeverity.Debug && string.IsNullOrEmpty(code))
        {
            throw new ArgumentException(
                "warning/error events require code.",
                nameof(code));
        }

        if (occurrenceId is null && severity != DiagnosticSeverity.Debug)
        {
            occurrenceId = NewOccurrenceId(sourceBoundary);
        }

        var cleanedDetails = DiagnosticRedaction.SanitizeDetails(details, paths);
        DiagnosticExceptionInfo? cleanedException = null;
        if (exceptionType is not null)
        {
            cleanedException = new DiagnosticExceptionInfo
            {
                Type = DiagnosticRedaction.SliceRunes(
                    exceptionType,
                    DiagnosticContract.MaxCodeLength),
                Stack = exceptionStack is null
                    ? null
                    : DiagnosticRedaction.Truncate(
                        DiagnosticRedaction.Redact(exceptionStack, paths),
                        DiagnosticContract.MaxExceptionStackLength),
            };
        }

        string? fingerprint = null;
        string? fingerprintVersion = null;
        if (severity != DiagnosticSeverity.Debug)
        {
            var family = FirstNonEmpty(
                errorFamily,
                exceptionType,
                DetailErrorFamily(cleanedDetails)) ?? string.Empty;
            var status = httpStatus ?? DetailHttpStatus(cleanedDetails);
            fingerprint = DiagnosticFingerprint.Compute(
                new FingerprintInputs
                {
                    Category = DiagnosticContract.WireValue(category),
                    Code = code,
                    ErrorFamily = family,
                    HttpStatus = status,
                    IntegrationId = integrationId,
                    Operation = operation,
                    ProviderId = providerId,
                    SourceBoundary = DiagnosticContract.WireValue(sourceBoundary),
                });
            fingerprintVersion = DiagnosticContract.FingerprintVersion;
        }

        var diagnosticEvent = new DiagnosticEvent
        {
            Schema = DiagnosticContract.Schema,
            OccurrenceId = occurrenceId,
            Timestamp = timestamp ?? DateTimeOffset.UtcNow,
            Severity = severity,
            Code = code,
            Category = category,
            SourceBoundary = sourceBoundary,
            Operation = operation,
            Message = DiagnosticRedaction.Truncate(
                DiagnosticRedaction.Redact(message, paths),
                DiagnosticContract.MaxMessageLength),
            TraceId = traceId,
            RequestId = requestId,
            ParentOccurrenceId = parentOccurrenceId,
            RunId = runId,
            StepId = stepId,
            Attempt = attempt,
            ProjectId = projectId,
            WorkflowId = workflowId,
            WorkflowVersion = workflowVersion,
            ProviderId = providerId,
            ModelId = modelId is null
                ? null
                : DiagnosticRedaction.Truncate(
                    DiagnosticRedaction.ScrubPaths(modelId, paths),
                    DiagnosticContract.MaxIdentifierLength),
            IntegrationId = integrationId,
            ConnectionId = connectionId,
            Retryable = retryable,
            Fingerprint = fingerprint,
            FingerprintVersion = fingerprintVersion,
            Details = cleanedDetails,
            Exception = cleanedException,
        };
        diagnosticEvent.Validate();
        return diagnosticEvent;
    }

    public static ErrorOccurrence ToOccurrence(
        DiagnosticEvent diagnosticEvent,
        string? errorFamily = null,
        int? httpStatus = null,
        DiagnosticPathScrubber? paths = null)
    {
        ArgumentNullException.ThrowIfNull(diagnosticEvent);
        if (diagnosticEvent.Severity == DiagnosticSeverity.Debug)
        {
            throw new InvalidOperationException(
                "debug events cannot become durable occurrences.");
        }

        if (string.IsNullOrEmpty(diagnosticEvent.Code))
        {
            throw new ArgumentException(
                "warning/error events require code.",
                nameof(diagnosticEvent));
        }

        var family = FirstNonEmpty(
            errorFamily,
            diagnosticEvent.Exception?.Type,
            DetailErrorFamily(diagnosticEvent.Details)) ?? string.Empty;
        var status = httpStatus ?? DetailHttpStatus(diagnosticEvent.Details);
        var occurrenceId = diagnosticEvent.OccurrenceId
            ?? NewOccurrenceId(diagnosticEvent.SourceBoundary);
        var fingerprint = diagnosticEvent.Fingerprint
            ?? DiagnosticFingerprint.Compute(
                new FingerprintInputs
                {
                    Category = DiagnosticContract.WireValue(diagnosticEvent.Category),
                    Code = diagnosticEvent.Code,
                    ErrorFamily = family,
                    HttpStatus = status,
                    IntegrationId = diagnosticEvent.IntegrationId,
                    Operation = diagnosticEvent.Operation,
                    ProviderId = diagnosticEvent.ProviderId,
                    SourceBoundary = DiagnosticContract.WireValue(
                        diagnosticEvent.SourceBoundary),
                });
        var occurrence = new ErrorOccurrence
        {
            Schema = DiagnosticContract.Schema,
            OccurrenceId = occurrenceId,
            Timestamp = diagnosticEvent.Timestamp,
            Severity = diagnosticEvent.Severity,
            Code = diagnosticEvent.Code,
            Category = diagnosticEvent.Category,
            SourceBoundary = diagnosticEvent.SourceBoundary,
            Operation = diagnosticEvent.Operation,
            Message = DiagnosticRedaction.Truncate(
                DiagnosticRedaction.Redact(diagnosticEvent.Message, paths),
                DiagnosticContract.MaxMessageLength),
            TraceId = diagnosticEvent.TraceId,
            RequestId = diagnosticEvent.RequestId,
            ParentOccurrenceId = diagnosticEvent.ParentOccurrenceId,
            RunId = diagnosticEvent.RunId,
            StepId = diagnosticEvent.StepId,
            Attempt = diagnosticEvent.Attempt,
            ProjectId = diagnosticEvent.ProjectId,
            WorkflowId = diagnosticEvent.WorkflowId,
            WorkflowVersion = diagnosticEvent.WorkflowVersion,
            ProviderId = diagnosticEvent.ProviderId,
            ModelId = diagnosticEvent.ModelId is null
                ? null
                : DiagnosticRedaction.ScrubPaths(diagnosticEvent.ModelId, paths),
            IntegrationId = diagnosticEvent.IntegrationId,
            ConnectionId = diagnosticEvent.ConnectionId,
            Retryable = diagnosticEvent.Retryable,
            Fingerprint = fingerprint,
            FingerprintVersion = DiagnosticContract.FingerprintVersion,
            Details = DiagnosticRedaction.SanitizeDetails(
                diagnosticEvent.Details,
                paths),
            ExceptionType = diagnosticEvent.Exception?.Type,
        };
        occurrence.Validate();
        return occurrence;
    }

    private static string? DetailErrorFamily(
        IReadOnlyDictionary<string, object?>? details)
    {
        if (details is null || !details.TryGetValue("error_family", out var value))
        {
            return null;
        }

        if (value is string text && !string.IsNullOrEmpty(text))
        {
            return text;
        }

        if (value is JsonElement element &&
            element.ValueKind == JsonValueKind.String)
        {
            var fromElement = element.GetString();
            return string.IsNullOrEmpty(fromElement) ? null : fromElement;
        }

        return null;
    }

    private static int? DetailHttpStatus(IReadOnlyDictionary<string, object?>? details)
    {
        if (details is null)
        {
            return null;
        }

        foreach (var key in new[] { "http_status", "status_code", "upstream_status" })
        {
            if (!details.TryGetValue(key, out var value))
            {
                continue;
            }

            if (TryGetInt32(value, out var integer))
            {
                return integer;
            }
        }

        return null;
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrEmpty(value));

    private static bool TryGetInt32(object? value, out int result)
    {
        switch (value)
        {
            case int integer:
                result = integer;
                return true;
            case long longInteger
                when longInteger is >= int.MinValue and <= int.MaxValue:
                result = (int)longInteger;
                return true;
            case short shortInteger:
                result = shortInteger;
                return true;
            case byte byteInteger:
                result = byteInteger;
                return true;
            case JsonElement element
                when element.ValueKind == JsonValueKind.Number &&
                     element.TryGetInt32(out var fromElement):
                result = fromElement;
                return true;
            default:
                result = 0;
                return false;
        }
    }
}
