using StoryForge.ShortDrama.Projects;
using StoryForge.ShortDrama.Story;

namespace StoryForge.ShortDrama.Context;

/// <summary>One character selected for an episode and why it is relevant.</summary>
public sealed record ContextCharacterItem(
    Character Character,
    IReadOnlyList<CharacterState> States,
    string Reason,
    bool IsRequired);

/// <summary>One location selected for an episode and why it is relevant.</summary>
public sealed record ContextLocationItem(Location Location, string Reason);

/// <summary>One approved canon fact selected for an episode and why.</summary>
public sealed record ContextCanonItem(CanonFact Fact, string Reason, bool IsRequired);

/// <summary>One location history entry treated as a prior event.</summary>
public sealed record ContextEventItem(
    string LocationId,
    string LocationName,
    LocationChange Change,
    string Reason);

/// <summary>One brief constraint carried into the context bundle.</summary>
public sealed record ContextConstraintItem(string Text, string Reason);

/// <summary>
/// A context item left out, with why. Usually an optional item dropped for the
/// budget or a dependency; it also records approved canon superseded by a newer
/// approved fact, which is absent even when its subject was required.
/// </summary>
public sealed record ContextOmission(string Kind, string Id, string Reason);

/// <summary>A required item that could not be resolved from the story bible.</summary>
public sealed record ContextUnresolved(string Kind, string Id, string Reason);

/// <summary>
/// The deterministic context for one episode: the selected characters,
/// locations, approved canon, prior events and constraints, the reason each was
/// included, and the text that would be sent to the model.
/// </summary>
public sealed class EpisodeContextBundle
{
    internal EpisodeContextBundle(
        Episode episode,
        IReadOnlyList<ContextCharacterItem> characters,
        IReadOnlyList<ContextLocationItem> locations,
        IReadOnlyList<ContextCanonItem> canonFacts,
        IReadOnlyList<ContextEventItem> events,
        IReadOnlyList<ContextConstraintItem> constraints,
        IReadOnlyList<ContextOmission> omissions,
        IReadOnlyList<ContextUnresolved> unresolved,
        int maxCharacters,
        string projectText,
        string text)
    {
        Episode = episode;
        Characters = characters;
        Locations = locations;
        CanonFacts = canonFacts;
        Events = events;
        Constraints = constraints;
        Omissions = omissions;
        Unresolved = unresolved;
        MaxCharacters = maxCharacters;
        ProjectText = projectText;
        Text = text;
    }

    public Episode Episode { get; }

    /// <summary>Required characters in brief-cast order, then supporting characters in bible order.</summary>
    public IReadOnlyList<ContextCharacterItem> Characters { get; }

    /// <summary>
    /// Locations tied to required or supporting characters: required-linked
    /// locations first, then supporting-linked, each in bible order.
    /// </summary>
    public IReadOnlyList<ContextLocationItem> Locations { get; }

    /// <summary>Required canon first, then supporting canon; each in bible order.</summary>
    public IReadOnlyList<ContextCanonItem> CanonFacts { get; }

    /// <summary>Location history entries for included locations, in location and history order.</summary>
    public IReadOnlyList<ContextEventItem> Events { get; }

    /// <summary>
    /// Brief constraints, in brief order: prose constraints, then banned terms,
    /// required mentions and the scene limit.
    /// </summary>
    public IReadOnlyList<ContextConstraintItem> Constraints { get; }

    /// <summary>
    /// Items left out and why; never a truncated item. Required context still in
    /// effect is never omitted here.
    /// </summary>
    public IReadOnlyList<ContextOmission> Omissions { get; }

    /// <summary>Required items that are not present in the story bible.</summary>
    public IReadOnlyList<ContextUnresolved> Unresolved { get; }

    /// <summary>The configured budget in characters.</summary>
    public int MaxCharacters { get; }

    /// <summary>
    /// The prompt-ready project context, without brief constraints. Prompt
    /// builders already render the brief, so including them again would repeat
    /// the same requirements in two forms.
    /// </summary>
    public string ProjectText { get; }

    /// <summary>The complete context text, including brief constraints.</summary>
    public string Text { get; }

    /// <summary>Size of <see cref="Text"/> in characters.</summary>
    public int CharacterCount => Text.Length;

    /// <summary>Whether a required brief cast member is missing from the bible.</summary>
    public bool HasUnresolvedRequired => Unresolved.Count > 0;
}

/// <summary>
/// The required context does not fit the configured budget. The assembler
/// rejects the bundle instead of truncating required characters or canon.
/// </summary>
public sealed class ContextBudgetExceededException : Exception
{
    public ContextBudgetExceededException(int requiredCharacters, int maxCharacters)
        : base(
            $"Required episode context is {requiredCharacters} characters; the budget is "
            + $"{maxCharacters}. Required context is never truncated; raise the budget "
            + "or trim the story bible.")
    {
        RequiredCharacters = requiredCharacters;
        MaxCharacters = maxCharacters;
    }

    /// <summary>Size of the context with every required item, in characters.</summary>
    public int RequiredCharacters { get; }

    /// <summary>The configured budget, in characters.</summary>
    public int MaxCharacters { get; }
}
