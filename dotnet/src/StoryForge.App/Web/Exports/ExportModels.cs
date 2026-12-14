using StoryForge.App.Web.Projects;

namespace StoryForge.App.Web.Exports;

/// <summary>One export file. It never carries an absolute path.</summary>
public sealed record ExportDto(
    string ExportId,
    string ProjectId,
    string FileName,
    string MediaType,
    long SizeBytes,
    DateTimeOffset CreatedAt,
    string DownloadUrl);

/// <summary>An export refused because the review gate is open.</summary>
public sealed record ExportBlockedDto(
    string Error,
    IReadOnlyList<QaBlockerDto> Blockers);

/// <summary>The stored bytes of one export.</summary>
public sealed record ExportFile(byte[] Bytes, string MediaType, string FileName);
