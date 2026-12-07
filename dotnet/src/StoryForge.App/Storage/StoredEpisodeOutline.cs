using StoryForge.Core.Episodes;

namespace StoryForge.App.Storage;

/// <summary>One durable outline stage, including its review state.</summary>
public sealed record StoredEpisodeOutline(
    string Directory,
    string OutlinePath,
    string MarkdownPath,
    EpisodeBrief Brief,
    EpisodeOutline Outline,
    OutlineReview Review,
    IReadOnlyList<string> AllowedCharacterIds,
    IReadOnlyList<string> AllowedLocationIds,
    IReadOnlyList<string> AllowedProps,
    DraftRecordScope Scope,
    string OutlineHash);

/// <summary>The durable scene plan derived from one approved outline.</summary>
public sealed record StoredEpisodeScenePlan(
    string Directory,
    string PlanPath,
    string MarkdownPath,
    EpisodeScenePlan Plan);
