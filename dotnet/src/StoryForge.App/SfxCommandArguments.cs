using System.Globalization;
using StoryForge.Core.Sfx;

namespace StoryForge.App;

/// <summary>One action of the <c>sfx</c> command family.</summary>
public enum SfxAction
{
    Help = 0,
    Add,
    List,
    Validate,
    Plan,
    Render,
    Credits,
}

/// <summary>Parsed arguments for the <c>sfx</c> command family.</summary>
public sealed record SfxCommandArguments(
    SfxAction Action,
    string? ProjectId,
    string? ProjectsPath,
    string? EpisodeId,
    string? OutlineId,
    string? PlacementId,
    bool AllPlacements,
    DistributionProfile Profile,
    string? GenerateMissingEngine,
    string? EffectId,
    string? Source,
    string? Licence,
    string? Attribution,
    IReadOnlyList<string> Tags,
    double? DurationSeconds,
    string? LibraryPath,
    string? Error)
{
    /// <summary>Parses one <c>sfx</c> command.</summary>
    public static SfxCommandArguments Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (args.Count < 2 || args[0] != "sfx")
        {
            return Help("A sound-effect action is required.");
        }

        if (args[1] is "--help" or "-h")
        {
            return Help(error: null);
        }

        SfxAction action = args[1] switch
        {
            "add" => SfxAction.Add,
            "list" => SfxAction.List,
            "validate" => SfxAction.Validate,
            "plan" => SfxAction.Plan,
            "render" => SfxAction.Render,
            "credits" => SfxAction.Credits,
            _ => SfxAction.Help,
        };
        if (action == SfxAction.Help)
        {
            return Help(
                $"Unknown sound-effect action '{args[1]}'. "
                + "Use add, list, validate, plan, render or credits.");
        }

        string? projectId = null;
        string? projectsPath = null;
        string? episodeId = null;
        string? outlineId = null;
        string? placementId = null;
        string? generateMissing = null;
        string? effectId = null;
        string? source = null;
        string? licence = null;
        string? attribution = null;
        string? libraryPath = null;
        var tags = new List<string>();
        double? duration = null;
        var allPlacements = false;
        var profile = DistributionProfile.Personal;

        for (var index = 2; index < args.Count; index++)
        {
            var argument = args[index];
            if (argument == "--all")
            {
                allPlacements = true;
                continue;
            }

            if (index + 1 >= args.Count || string.IsNullOrWhiteSpace(args[index + 1]))
            {
                return Help($"Option '{argument}' needs a value.");
            }

            var value = args[++index];
            switch (argument)
            {
                case "--project":
                    projectId = value;
                    break;
                case "--projects":
                    projectsPath = value;
                    break;
                case "--episode":
                    episodeId = value;
                    break;
                case "--outline":
                    outlineId = value;
                    break;
                case "--cue":
                    placementId = value;
                    break;
                case "--profile":
                    if (!Enum.TryParse<DistributionProfile>(value, ignoreCase: true, out profile))
                    {
                        return Help(
                            $"Unknown profile '{value}'. Use personal or commercial.");
                    }

                    break;
                case "--generate-missing":
                    generateMissing = value;
                    break;
                case "--id":
                    effectId = value;
                    break;
                case "--source":
                    source = value;
                    break;
                case "--licence":
                case "--license":
                    licence = value;
                    break;
                case "--attribution":
                    attribution = value;
                    break;
                case "--tags":
                    tags.AddRange(value.Split(
                        ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                    break;
                case "--duration":
                    if (!double.TryParse(
                        value,
                        NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture,
                        out var parsed)
                        || parsed <= 0)
                    {
                        return Help($"Option '--duration' needs a positive number; got '{value}'.");
                    }

                    duration = parsed;
                    break;
                case "--path":
                    libraryPath = value;
                    break;
                default:
                    return Help($"Unknown argument '{argument}' for 'sfx {args[1]}'.");
            }
        }

        if (projectId is null)
        {
            return Help("Option '--project' is required for 'sfx'.");
        }

        if (action is SfxAction.Plan or SfxAction.Render or SfxAction.Credits
            && outlineId is null)
        {
            return Help($"Option '--outline' is required for 'sfx {args[1]}'.");
        }

        if (action == SfxAction.Add
            && (effectId is null || source is null || licence is null || libraryPath is null))
        {
            return Help(
                "'sfx add' requires --id, --source, --licence and --path.");
        }

        if (action == SfxAction.Render && allPlacements == (placementId is not null))
        {
            return Help(
                "Specify exactly one of '--cue <cue-id>' or '--all' for 'sfx render'.");
        }

        return new SfxCommandArguments(
            action,
            projectId,
            projectsPath,
            episodeId,
            outlineId,
            placementId,
            allPlacements,
            profile,
            generateMissing,
            effectId,
            source,
            licence,
            attribution,
            tags,
            duration,
            libraryPath,
            Error: null);
    }

    private static SfxCommandArguments Help(string? error) =>
        new(
            SfxAction.Help,
            null,
            null,
            null,
            null,
            null,
            false,
            DistributionProfile.Personal,
            null,
            null,
            null,
            null,
            null,
            Array.Empty<string>(),
            null,
            null,
            error);
}
