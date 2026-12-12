using System.Globalization;
using System.Text;

namespace StoryForge.ShortDrama.Shots;

/// <summary>
/// One planned camera setup derived from a scene. The shot carries the exact
/// prompt and the reference images the planner recorded, so the record is
/// auditable without rerunning the planner. The references stay in the record:
/// the media contract has no image input, so they are not sent to an engine.
/// </summary>
public sealed record Shot
{
    public required string Id { get; init; }

    public required string SceneId { get; init; }

    /// <summary>One-based position of the shot within its scene.</summary>
    public required int Number { get; init; }

    /// <summary>Framing, such as wide, medium or close-up.</summary>
    public required string Framing { get; init; }

    /// <summary>Camera move, such as static or slow push in.</summary>
    public required string CameraMove { get; init; }

    /// <summary>Planned duration of the shot on the timeline.</summary>
    public required double TargetSeconds { get; init; }

    public required IReadOnlyList<string> CharacterIds { get; init; }

    public string? LocationId { get; init; }

    /// <summary>Stable seed derived from the scene, shot number and style hash.</summary>
    public required long Seed { get; init; }

    public required string Prompt { get; init; }

    /// <summary>Style-bible reference images for characters present in the shot.</summary>
    public IReadOnlyList<string> ReferenceImagePaths { get; init; } =
        Array.Empty<string>();

    /// <summary>Canonical text whose hash identifies this shot version.</summary>
    public string CanonicalText()
    {
        var text = new StringBuilder()
            .Append("id\t").Append(Id).Append('\n')
            .Append("scene\t").Append(SceneId).Append('\n')
            .Append("number\t").Append(Number.ToString(CultureInfo.InvariantCulture)).Append('\n')
            .Append("framing\t").Append(Framing).Append('\n')
            .Append("camera\t").Append(CameraMove).Append('\n')
            .Append("seconds\t").Append(
                TargetSeconds.ToString("0.###", CultureInfo.InvariantCulture)).Append('\n')
            .Append("characters\t").AppendJoin(",", CharacterIds).Append('\n')
            .Append("location\t").Append(LocationId ?? string.Empty).Append('\n')
            .Append("seed\t").Append(Seed.ToString(CultureInfo.InvariantCulture)).Append('\n')
            .Append("prompt\t").Append(Prompt).Append('\n')
            .Append("references\t").AppendJoin(",", ReferenceImagePaths).Append('\n');
        return text.ToString();
    }
}
