using StoryForge.Core.Episodes;

namespace StoryForge.Core.Drafts;

/// <summary>
/// Everything one drafting run produced, in a form that survives the process:
/// the brief, the draft and its provenance, the lint result, and which prompt
/// version produced it.
/// </summary>
public sealed record DraftRecord
{
    /// <summary>Version of this record shape, so old files stay readable.</summary>
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    /// <summary>Identifier of this record; also the directory name.</summary>
    public required string Id { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>Prompt template version that produced the draft.</summary>
    public required string PromptVersion { get; init; }

    public required EpisodeBrief Brief { get; init; }

    public required EpisodeDraft Draft { get; init; }

    public required LintReport Lint { get; init; }
}
