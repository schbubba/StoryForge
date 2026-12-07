using StoryForge.Core.Drafts;
using StoryForge.Core.Episodes;

namespace StoryForge.App.Storage;

/// <summary>Paths and record for one persisted draft.</summary>
public sealed record StoredDraft(
    string Directory,
    string RecordPath,
    string TextPath,
    DraftRecord Record);

/// <summary>The durable plan stage written before the draft stage starts.</summary>
public sealed record StoredPlanStage(
    string Directory,
    string StagePath,
    EpisodeArtifacts Artifacts,
    GenerationStageProvenance Provenance);
