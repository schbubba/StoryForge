using System.Text.Json;
using System.Text.Json.Nodes;

namespace StoryForge.App.Web.Projects;

/// <summary>Creates one project with optional safe settings.</summary>
public sealed record ProjectCreateRequestDto(
    string Name,
    string? Description,
    JsonElement? Settings = null,
    string? OrganizationId = null);

/// <summary>Changes a project. A null field stays unchanged.</summary>
public sealed record ProjectUpdateRequestDto(
    string? Name,
    string? Description,
    JsonElement? Settings = null);

/// <summary>One project in a list, with its run count.</summary>
public sealed record ProjectSummaryDto(
    string ProjectId,
    string Name,
    string? Description,
    string Status,
    int RunCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string? OrganizationId = null);

/// <summary>One project. It never carries an absolute path.</summary>
public sealed record ProjectDetailDto(
    string ProjectId,
    string Name,
    string? Description,
    string Status,
    JsonNode Settings,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string? OrganizationId = null);

/// <summary>One pending approval across the project's runs.</summary>
public sealed record ProjectApprovalDto(
    string RunId,
    string StepId,
    int Attempt,
    int AgeSeconds,
    string RunLink);

/// <summary>An archive refused because runs are still active.</summary>
public sealed record ProjectArchiveBlockedDto(
    string Error,
    IReadOnlyList<string> BlockingRunIds);
