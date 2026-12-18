namespace StoryForge.App.Web.Settings;

/// <summary>One diagnostics bundle on disk. It carries no absolute path.</summary>
public sealed record DiagnosticsBundleDto(
    string BundleId,
    DateTimeOffset CreatedAt,
    long SizeBytes,
    string DownloadUrl);

/// <summary>One redacted warning or error occurrence for the read API.</summary>
public sealed record DiagnosticOccurrenceDto(
    string Schema,
    string OccurrenceId,
    DateTimeOffset Timestamp,
    string Severity,
    string Code,
    string Category,
    string SourceBoundary,
    string Operation,
    string Message,
    string? TraceId,
    string? RequestId,
    string? ParentOccurrenceId,
    string? RunId,
    string? StepId,
    int? Attempt,
    string? ProjectId,
    string? WorkflowId,
    string? WorkflowVersion,
    string? ProviderId,
    string? ModelId,
    string? IntegrationId,
    string? ConnectionId,
    bool? Retryable,
    string Fingerprint,
    string FingerprintVersion,
    IReadOnlyDictionary<string, object?>? Details,
    string? ExceptionType);

/// <summary>One page of redacted occurrences, merged from host and runtime.</summary>
public sealed record DiagnosticOccurrenceListDto(
    IReadOnlyList<DiagnosticOccurrenceDto> Items,
    int Total,
    int Limit,
    int Offset,
    bool RuntimeUnavailable);

/// <summary>One fingerprint group over stored occurrences.</summary>
public sealed record DiagnosticFingerprintSummaryDto(
    string Fingerprint,
    string FingerprintVersion,
    string Code,
    string Severity,
    string Category,
    string Message,
    int Count,
    DateTimeOffset FirstSeenAt,
    DateTimeOffset LastSeenAt);

/// <summary>Fingerprint groups, aggregated on read.</summary>
public sealed record DiagnosticFingerprintListDto(
    IReadOnlyList<DiagnosticFingerprintSummaryDto> Items,
    bool RuntimeUnavailable);

/// <summary>RFC 9457 problem details for an unhandled host request fault.</summary>
public sealed record ProblemDetailsResponseDto(
    string Type,
    string Title,
    int Status,
    string Code,
    string Detail,
    string TraceId,
    IReadOnlyList<Workflows.WorkflowDiagnosticDto>? Diagnostics = null);
