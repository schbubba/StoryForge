using InferencePlatform.Contracts.Models;

namespace StoryForge.App;

/// <summary>
/// The four explicit locality flags. They are neutral by default; no command
/// silently prefers local or cloud execution.
/// </summary>
public static class LocalityArguments
{
    /// <summary>
    /// Applies a locality flag to the parsed requirements. Returns false when
    /// the argument is not a locality flag.
    /// </summary>
    public static bool TryApply(
        string argument,
        ref Locality? required,
        ref Locality? preferred)
    {
        ArgumentNullException.ThrowIfNull(argument);

        switch (argument)
        {
            case "--local-only":
                required = Locality.Local;
                return true;
            case "--cloud-only":
                required = Locality.Cloud;
                return true;
            case "--prefer-local":
                preferred = Locality.Local;
                return true;
            case "--prefer-cloud":
                preferred = Locality.Cloud;
                return true;
            default:
                return false;
        }
    }

    /// <summary>Applies an explicit ranking objective; false for other flags.</summary>
    public static bool TryApplyPolicy(
        string argument, ref SelectionObjective? objective)
    {
        ArgumentNullException.ThrowIfNull(argument);
        switch (argument)
        {
            case "--policy":
                // The value is consumed by the caller after the flag is seen.
                return true;
            default:
                return false;
        }
    }

    public static bool TryParsePolicy(string value, out SelectionObjective objective)
    {
        switch (value.Trim().ToLowerInvariant())
        {
            case "balanced":
                objective = SelectionObjective.Balanced;
                return true;
            case "quality":
                objective = SelectionObjective.Quality;
                return true;
            case "cost":
                objective = SelectionObjective.Cost;
                return true;
            case "latency":
                objective = SelectionObjective.Latency;
                return true;
            default:
                objective = SelectionObjective.Balanced;
                return false;
        }
    }

    /// <summary>
    /// Rejects a required and preferred locality that contradict each other.
    /// Repeating the same side is allowed.
    /// </summary>
    public static string? Validate(Locality? required, Locality? preferred) =>
        required is not null && preferred is not null && required != preferred
            ? "Required and preferred locality contradict each other."
            : null;
}
