using StoryForge.ShortDrama.Episodes;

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

/// <summary>One generated scene stored beside its approved outline and plan.</summary>
public sealed record StoredSceneArtifact(
    string Directory,
    string SceneId,
    int Number,
    string TextPath,
    string MetadataPath,
    string Text,
    int WordCount,
    GenerationStageProvenance Provenance);

/// <summary>One assembled episode draft and the findings from its deterministic checks.</summary>
public sealed record StoredEpisodeAssembly(
    string Directory,
    string DraftPath,
    string MetadataPath,
    EpisodeAssembly Assembly,
    GenerationStageProvenance Provenance);
