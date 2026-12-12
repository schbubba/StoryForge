using System.Text;
using System.Text.Json.Serialization;

namespace StoryForge.ShortDrama.Episodes;

/// <summary>Review state of one stored outline.</summary>
public enum OutlineReviewStatus
{
    Draft,
    Approved,
    Rejected,
}

/// <summary>
/// A durable review decision for an outline. Approval is required before the
/// outline may be turned into a scene plan.
/// </summary>
public sealed record OutlineReview(
    OutlineReviewStatus Status,
    string? Approver = null,
    DateTimeOffset? DecidedAt = null,
    string? Notes = null)
{
    public static OutlineReview Draft { get; } =
        new(OutlineReviewStatus.Draft);

    public OutlineReview Approve(string approver, DateTimeOffset now, string? notes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(approver);

        return new OutlineReview(
            OutlineReviewStatus.Approved,
            approver.Trim(),
            now,
            string.IsNullOrWhiteSpace(notes) ? null : notes.Trim());
    }

    public OutlineReview Reject(string approver, DateTimeOffset now, string? notes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(approver);

        return new OutlineReview(
            OutlineReviewStatus.Rejected,
            approver.Trim(),
            now,
            string.IsNullOrWhiteSpace(notes) ? null : notes.Trim());
    }
}

/// <summary>
/// A structured episode outline: ordered acts and scenes, each scene naming its
/// objective, beats, cast, locations and local continuity constraints.
/// </summary>
public sealed record EpisodeOutline
{
    public required string Title { get; init; }

    public required string Logline { get; init; }

    public required IReadOnlyList<EpisodeOutlineAct> Acts { get; init; }

    public IReadOnlyList<string> Continuity { get; init; } = Array.Empty<string>();

    /// <summary>Every scene in act and scene order.</summary>
    [JsonIgnore]
    public IReadOnlyList<EpisodeOutlineScene> Scenes =>
        Acts.SelectMany(act => act.Scenes).ToArray();

    /// <summary>Renders the outline as the Markdown stored beside the JSON.</summary>
    public string RenderMarkdown()
    {
        var text = new StringBuilder()
            .Append("# ").Append(Title).Append("\n\n")
            .Append(Logline).Append("\n");

        foreach (var act in Acts)
        {
            text.Append("\n## ").Append(act.Id).Append(": ").Append(act.Summary)
                .Append("\n");

            foreach (var scene in act.Scenes)
            {
                text.Append("\n### ").Append(scene.Id).Append(": ")
                    .Append(scene.Objective).Append("\n\n");

                text.Append("Beats:\n");
                foreach (var beat in scene.Beats)
                {
                    text.Append("- ").Append(beat).Append("\n");
                }

                if (scene.CharacterIds.Count > 0)
                {
                    text.Append("\nCharacters: ")
                        .AppendJoin(", ", scene.CharacterIds).Append("\n");
                }

                if (scene.LocationIds.Count > 0)
                {
                    text.Append("Locations: ")
                        .AppendJoin(", ", scene.LocationIds).Append("\n");
                }

                if (scene.Props.Count > 0)
                {
                    text.Append("Props: ")
                        .AppendJoin(", ", scene.Props).Append("\n");
                }

                if (scene.Continuity.Count > 0)
                {
                    text.Append("\nContinuity:\n");
                    foreach (var item in scene.Continuity)
                    {
                        text.Append("- ").Append(item).Append("\n");
                    }
                }
            }
        }

        if (Continuity.Count > 0)
        {
            text.Append("\n## Continuity\n");
            foreach (var item in Continuity)
            {
                text.Append("- ").Append(item).Append("\n");
            }
        }

        return text.ToString().TrimEnd() + "\n";
    }

    /// <summary>
    /// Rejects references to characters or locations that are not available in
    /// the current story bible. A null set means that kind is not constrained.
    /// </summary>
    /// <exception cref="InvalidDataException">A scene names an unknown id.</exception>
    public void ValidateReferences(
        IReadOnlySet<string>? characterIds,
        IReadOnlySet<string>? locationIds,
        IReadOnlySet<string>? propIds = null) =>
        EpisodeOutlineValidator.ValidateReferences(
            this,
            characterIds,
            locationIds,
            propIds);

}

/// <summary>One act in an outline.</summary>
public sealed record EpisodeOutlineAct(
    string Id,
    string Summary,
    IReadOnlyList<EpisodeOutlineScene> Scenes);

/// <summary>One planned scene in an outline.</summary>
public sealed record EpisodeOutlineScene(
    string Id,
    string Objective,
    IReadOnlyList<string> Beats,
    IReadOnlyList<string> CharacterIds,
    IReadOnlyList<string> LocationIds,
    IReadOnlyList<string> Props,
    IReadOnlyList<string> Continuity);
