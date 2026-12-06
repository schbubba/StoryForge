using System.Text.Json;
using StoryForge.Core.Episodes;

namespace StoryForge.App;

/// <summary>Reads an <see cref="EpisodeBrief"/> from a JSON file.</summary>
/// <remarks>
/// The file is the author's input, so property names are case-insensitive and
/// comments and trailing commas are tolerated. Unknown properties are ignored;
/// missing or invalid values are rejected by <see cref="EpisodeBrief.Create"/>.
/// </remarks>
public static class BriefFile
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static async Task<EpisodeBrief> ReadAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        return Parse(json);
    }

    public static EpisodeBrief Parse(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        var document = JsonSerializer.Deserialize<BriefDocument>(json, Options)
            ?? throw new ArgumentException("The brief file is empty.", nameof(json));

        var length = document.TargetMinutes is null && document.TargetWords is null
            ? null
            : new EpisodeLength(document.TargetMinutes, document.TargetWords);

        return EpisodeBrief.Create(
            document.Title ?? string.Empty,
            document.Premise ?? string.Empty,
            document.Tone,
            length,
            document.Constraints,
            ParseCast(document.Cast),
            document.BannedTerms,
            document.RequiredMentions,
            document.MaxScenes);
    }

    private static CastMember[]? ParseCast(IReadOnlyList<CastDocument?>? cast)
    {
        if (cast is null)
        {
            return null;
        }

        var members = new CastMember[cast.Count];
        for (var index = 0; index < cast.Count; index++)
        {
            var member = cast[index]
                ?? throw new ArgumentException($"Cast member {index + 1} must be an object.", "json");
            members[index] = CastMember.Create(
                member.Name ?? string.Empty,
                member.Role,
                member.Description);
        }

        return members;
    }
}

/// <summary>JSON shape of a brief file; mapped to the validated domain type.</summary>
internal sealed record BriefDocument(
    string? Title,
    string? Premise,
    string? Tone,
    int? TargetMinutes,
    int? TargetWords,
    IReadOnlyList<string>? Constraints,
    IReadOnlyList<CastDocument?>? Cast,
    IReadOnlyList<string>? BannedTerms,
    IReadOnlyList<string>? RequiredMentions,
    int? MaxScenes);

/// <summary>JSON shape of one cast entry.</summary>
internal sealed record CastDocument(
    string? Name,
    string? Role,
    string? Description);
