using StoryForge.Core.Common;

namespace StoryForge.ShortDrama.Story;

/// <summary>
/// Temporary character state for one episode or scene. This is deliberately
/// separate from <see cref="Character"/> so clothing, injuries and knowledge
/// gained in one episode never become permanent traits by accident.
/// </summary>
public sealed record CharacterState
{
    /// <summary>Most clothing, injury or temporary-knowledge entries one state may carry.</summary>
    public const int MaxEntries = 20;

    /// <summary>Longest accepted clothing, injury or temporary-knowledge entry.</summary>
    public const int EntryMaxLength = 500;

    private CharacterState(
        string episodeId,
        int? sceneNumber,
        IReadOnlyList<string> clothing,
        IReadOnlyList<string> injuries,
        IReadOnlyList<string> temporaryKnowledge)
    {
        EpisodeId = episodeId;
        SceneNumber = sceneNumber;
        Clothing = clothing;
        Injuries = injuries;
        TemporaryKnowledge = temporaryKnowledge;
    }

    /// <summary>Episode this state belongs to.</summary>
    public string EpisodeId { get; }

    /// <summary>Optional 1-based scene within the episode; null means the whole episode.</summary>
    public int? SceneNumber { get; }

    /// <summary>Clothing worn at this point in the episode.</summary>
    public IReadOnlyList<string> Clothing { get; }

    /// <summary>Injuries present at this point in the episode.</summary>
    public IReadOnlyList<string> Injuries { get; }

    /// <summary>Knowledge learned temporarily during this episode or scene.</summary>
    public IReadOnlyList<string> TemporaryKnowledge { get; }

    /// <summary>Validates and trims an episode id used by a state.</summary>
    /// <exception cref="ArgumentException">The id is not a lowercase slug.</exception>
    public static string ValidateEpisodeId(string episodeId) =>
        SlugId.Validate(episodeId, nameof(episodeId), "Episode id");

    /// <summary>Creates a temporary state, or throws when a field is unusable.</summary>
    /// <exception cref="ArgumentException">The episode id or an entry is unusable.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The scene number is less than one.</exception>
    public static CharacterState Create(
        string episodeId,
        int? sceneNumber = null,
        IEnumerable<string>? clothing = null,
        IEnumerable<string>? injuries = null,
        IEnumerable<string>? temporaryKnowledge = null)
    {
        if (sceneNumber is <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sceneNumber),
                sceneNumber,
                "Scene number must be positive when set.");
        }

        return new CharacterState(
            ValidateEpisodeId(episodeId),
            sceneNumber,
            StoryList.Validate(
                clothing,
                nameof(clothing),
                "Clothing",
                MaxEntries,
                EntryMaxLength),
            StoryList.Validate(
                injuries,
                nameof(injuries),
                "Injury",
                MaxEntries,
                EntryMaxLength),
            StoryList.Validate(
                temporaryKnowledge,
                nameof(temporaryKnowledge),
                "Temporary knowledge",
                MaxEntries,
                EntryMaxLength));
    }
}
