namespace StoryForge.App.Web.Reporting;

/// <summary>Request body for a new report generation job.</summary>
public sealed record ReportGenerationRequestDto(
    string ReportKey,
    int DefinitionVersion,
    string TemplateKey,
    int TemplateVersion,
    string Format,
    IReadOnlyDictionary<string, string?>? Parameters = null,
    DateTimeOffset? AsOf = null,
    string? TimeZone = null,
    string? Locale = null);

/// <summary>Optional body for a refresh request.</summary>
public sealed record ReportGenerationRefreshRequestDto(
    DateTimeOffset? AsOf = null,
    string? TimeZone = null,
    string? Locale = null);

/// <summary>One typed provenance reference for a generation.</summary>
public sealed record ReportSourceReferenceDto(
    string SourceType,
    string SourceId,
    string? SourceVersion,
    string? SourceHash,
    string? BindingId,
    DateTimeOffset CreatedAt);

/// <summary>Generation status and provenance without stored bytes or parameters.</summary>
public sealed record ReportGenerationDto(
    string GenerationId,
    string OrganizationId,
    string? ProjectId,
    string ReportKey,
    int DefinitionVersion,
    string TemplateKey,
    int TemplateVersion,
    string Format,
    string ReviewPolicy,
    string State,
    int Attempts,
    int MaxAttempts,
    string? ErrorCode,
    bool CancellationRequested,
    string? RendererId,
    string? RendererVersion,
    string? OutputArtifactId,
    int? OutputArtifactVersion,
    string? OutputSha256,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? TerminalAt,
    DateTimeOffset? SnapshotExpiresAt,
    bool SnapshotExpired,
    string RequestKind,
    string? PreviousGenerationId,
    string? OutputContentUrl = null,
    IReadOnlyList<ReportSourceReferenceDto>? Sources = null);

public sealed record ReportGenerationCreateOutcome(
    ReportGenerationDto Job,
    bool Created);

public sealed record ReportGenerationCancelOutcome(
    ReportGenerationDto Job,
    bool Changed);

public sealed record ReportGenerationDownload(
    ReportGenerationDto Job,
    byte[] Bytes,
    string MediaType,
    string FileName);
