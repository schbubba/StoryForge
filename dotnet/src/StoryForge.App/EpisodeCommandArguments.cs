using InferencePlatform.Contracts.Models;

namespace StoryForge.App;

/// <summary>One action of the outline-first episode workflow.</summary>
public enum EpisodeAction
{
    Help = 0,
    Outline,
    Show,
    Approve,
    Reject,
    Plan,
    Generate,
    Assemble,
    Shots,
}

/// <summary>One action of the <c>episode shots</c> command.</summary>
public enum EpisodeShotsAction
{
    Plan = 0,
    Generate,
    Style,
}

/// <summary>Parsed arguments for the <c>episode</c> command family.</summary>
public sealed record EpisodeCommandArguments(
    EpisodeAction Action,
    string? BriefPath,
    string? Id,
    string? DraftsPath,
    string? ProjectId,
    string? EpisodeId,
    string? ProjectsPath,
    string? ProviderId,
    string? ModelId,
    string? Approver,
    string? Notes,
    string? Error,
    string? SceneId = null,
    Locality? RequiredLocality = null,
    Locality? PreferredLocality = null,
    SelectionObjective? Objective = null,
    EpisodeShotsAction? ShotsAction = null,
    string? ShotId = null,
    string? ShotsEngineId = null,
    string? VisualStyle = null,
    string? Palette = null,
    string? Era = null,
    string? AspectRatio = null,
    IReadOnlyList<string>? CharacterReferences = null,
    bool AllShots = false,
    string? OutPath = null,
    int? Fps = null,
    double? LoudnessLufs = null)
{
    /// <summary>Parses one <c>episode</c> command.</summary>
    public static EpisodeCommandArguments Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (args.Count < 2 || args[0] != "episode")
        {
            return Help("An episode action is required.");
        }

        if (args[1] is "--help" or "-h")
        {
            return new EpisodeCommandArguments(
                EpisodeAction.Help,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                Error: null,
                SceneId: null);
        }

        var action = args[1] switch
        {
            "outline" => EpisodeAction.Outline,
            "show" => EpisodeAction.Show,
            "approve" => EpisodeAction.Approve,
            "reject" => EpisodeAction.Reject,
            "plan" => EpisodeAction.Plan,
            "generate" => EpisodeAction.Generate,
            "assemble" => EpisodeAction.Assemble,
            "shots" => EpisodeAction.Shots,
            _ => EpisodeAction.Help,
        };

        if (action == EpisodeAction.Help)
        {
            return Help($"Unknown episode action '{args[1]}'.");
        }

        EpisodeShotsAction? shotsAction = null;
        var start = 2;
        if (action == EpisodeAction.Shots)
        {
            if (args.Count < 3)
            {
                return Help("An episode shots action is required: plan, generate or style.");
            }

            shotsAction = args[2] switch
            {
                "plan" => EpisodeShotsAction.Plan,
                "generate" => EpisodeShotsAction.Generate,
                "style" => EpisodeShotsAction.Style,
                _ => null,
            };
            if (shotsAction is null)
            {
                return Help($"Unknown episode shots action '{args[2]}'.");
            }

            start = 3;
        }

        string? briefPath = null;
        string? id = null;
        string? draftsPath = null;
        string? projectId = null;
        string? episodeId = null;
        string? projectsPath = null;
        string? providerId = null;
        string? modelId = null;
        string? approver = null;
        string? notes = null;
        string? sceneId = null;
        Locality? requiredLocality = null;
        Locality? preferredLocality = null;
        SelectionObjective? objective = null;
        string? shotId = null;
        string? shotsEngineId = null;
        string? visualStyle = null;
        string? palette = null;
        string? era = null;
        string? aspectRatio = null;
        var references = new List<string>();
        var allShots = false;
        string? outPath = null;
        int? fps = null;
        double? loudness = null;

        for (var index = start; index < args.Count; index++)
        {
            var argument = args[index];
            if (argument == "--all")
            {
                if (action != EpisodeAction.Shots
                    || shotsAction != EpisodeShotsAction.Generate)
                {
                    return Help($"Unknown argument '--all' for 'episode {args[1]}'.");
                }

                allShots = true;
                continue;
            }
            if (argument == "--policy")
            {
                if (index + 1 >= args.Count
                    || !LocalityArguments.TryParsePolicy(args[index + 1], out var policy))
                {
                    return Help("Option '--policy' needs balanced, quality, cost or latency.");
                }

                objective = policy;
                index++;
                continue;
            }

            if (LocalityArguments.TryApply(
                argument, ref requiredLocality, ref preferredLocality))
            {
                continue;
            }

            if (!IsAllowed(action, argument, shotsAction))
            {
                return Help(
                    $"Unknown argument '{argument}' for 'episode {args[1]}'.");
            }

            if (index + 1 >= args.Count || string.IsNullOrWhiteSpace(args[index + 1]))
            {
                return Help($"Option '{argument}' needs a value.");
            }

            var value = args[++index];
            switch (argument)
            {
                case "--brief":
                    briefPath = value;
                    break;
                case "--id":
                    id = value;
                    break;
                case "--drafts":
                    draftsPath = value;
                    break;
                case "--project":
                    projectId = value;
                    break;
                case "--episode":
                    episodeId = value;
                    break;
                case "--projects":
                    projectsPath = value;
                    break;
                case "--provider":
                    providerId = value;
                    break;
                case "--model":
                    modelId = value;
                    break;
                case "--approver":
                    approver = value;
                    break;
                case "--notes":
                    notes = value;
                    break;
                case "--scene":
                    sceneId = value;
                    break;
                case "--outline":
                    id = value;
                    break;
                case "--shot":
                    shotId = value;
                    break;
                case "--engine":
                    shotsEngineId = value;
                    break;
                case "--style":
                    visualStyle = value;
                    break;
                case "--palette":
                    palette = value;
                    break;
                case "--era":
                    era = value;
                    break;
                case "--aspect":
                    aspectRatio = value;
                    break;
                case "--reference":
                    references.Add(value);
                    break;
                case "--out":
                    outPath = value;
                    break;
                case "--fps":
                    if (!int.TryParse(
                            value,
                            System.Globalization.NumberStyles.Integer,
                            System.Globalization.CultureInfo.InvariantCulture,
                            out var parsedFps)
                        || parsedFps is < 1 or > 120)
                    {
                        return Help("Option '--fps' needs a whole number from 1 to 120.");
                    }

                    fps = parsedFps;
                    break;
                case "--loudness":
                    if (!double.TryParse(
                        value,
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out var parsedLoudness)
                        || parsedLoudness is < -40 or > -5)
                    {
                        return Help("Option '--loudness' needs a value from -40 to -5 LUFS.");
                    }

                    loudness = parsedLoudness;
                    break;
            }
        }

        if (outPath is not null && action != EpisodeAction.Assemble)
        {
            return Help("Option '--out' is only valid for 'episode assemble'.");
        }

        if ((fps is not null || loudness is not null) && action != EpisodeAction.Assemble)
        {
            return Help("Options '--fps' and '--loudness' are only valid for 'episode assemble'.");
        }

        if (outPath is not null && projectId is null)
        {
            return Help("Option '--out' requires '--project'.");
        }

        if (action == EpisodeAction.Shots && projectId is null)
        {
            return Help($"Option '--project' is required for 'episode shots {args[2]}'.");
        }

        if (action == EpisodeAction.Shots && shotsAction != EpisodeShotsAction.Style && id is null)
        {
            return Help($"Option '--outline' is required for 'episode shots {args[2]}'.");
        }

        if (allShots && shotId is not null)
        {
            return Help("Options '--shot' and '--all' cannot be used together.");
        }

        if (shotsAction == EpisodeShotsAction.Generate && !allShots && shotId is null)
        {
            return Help(
                "Specify exactly one of '--shot <shot-id>' or '--all' for "
                + "'episode shots generate'.");
        }

        if (action == EpisodeAction.Outline && briefPath is null)
        {
            return Help("Option '--brief' is required for 'episode outline'.");
        }

        if (action is not (EpisodeAction.Outline or EpisodeAction.Shots) && id is null)
        {
            return Help($"Option '--id' is required for 'episode {args[1]}'.");
        }

        if (projectId is not null && draftsPath is not null)
        {
            return Help("Options '--project' and '--drafts' cannot be used together.");
        }

        if (episodeId is not null && projectId is null)
        {
            return Help("Option '--episode' requires '--project'.");
        }

        if (projectsPath is not null && projectId is null)
        {
            return Help("Option '--projects' requires '--project'.");
        }

        if (LocalityArguments.Validate(requiredLocality, preferredLocality) is { } error)
        {
            return Help(error);
        }

        return new EpisodeCommandArguments(
            action,
            briefPath,
            id,
            draftsPath,
            projectId,
            episodeId,
            projectsPath,
            providerId,
            modelId,
            approver,
            notes,
            Error: null,
            SceneId: sceneId,
            RequiredLocality: requiredLocality,
            PreferredLocality: preferredLocality,
            Objective: objective,
            ShotsAction: shotsAction,
            ShotId: shotId,
            ShotsEngineId: shotsEngineId,
            VisualStyle: visualStyle,
            Palette: palette,
            Era: era,
            AspectRatio: aspectRatio,
            CharacterReferences: references,
            AllShots: allShots,
            OutPath: outPath,
            Fps: fps,
            LoudnessLufs: loudness);
    }

    private static bool IsAllowed(
        EpisodeAction action,
        string argument,
        EpisodeShotsAction? shotsAction = null) =>
        argument switch
        {
            "--brief" => action == EpisodeAction.Outline,
            "--id" => action != EpisodeAction.Outline,
            "--drafts" => true,
            "--project" => true,
            "--episode" => action is EpisodeAction.Outline
                or EpisodeAction.Shots
                or EpisodeAction.Assemble,
            "--projects" => true,
            "--outline" => action == EpisodeAction.Shots,
            "--shot" => action == EpisodeAction.Shots
                && shotsAction == EpisodeShotsAction.Generate,
            "--engine" => action == EpisodeAction.Shots
                && shotsAction == EpisodeShotsAction.Generate,
            "--style" => action == EpisodeAction.Shots
                && shotsAction == EpisodeShotsAction.Style,
            "--palette" => action == EpisodeAction.Shots
                && shotsAction == EpisodeShotsAction.Style,
            "--era" => action == EpisodeAction.Shots
                && shotsAction == EpisodeShotsAction.Style,
            "--aspect" => action == EpisodeAction.Shots
                && shotsAction == EpisodeShotsAction.Style,
            "--reference" => action == EpisodeAction.Shots
                && shotsAction == EpisodeShotsAction.Style,
            "--provider" => action is EpisodeAction.Outline or EpisodeAction.Generate,
            "--model" => action is EpisodeAction.Outline or EpisodeAction.Generate,
            "--approver" => action is EpisodeAction.Approve or EpisodeAction.Reject,
            "--notes" => action is EpisodeAction.Approve or EpisodeAction.Reject,
            "--scene" => action == EpisodeAction.Generate,
            "--out" => action == EpisodeAction.Assemble,
            "--fps" => action == EpisodeAction.Assemble,
            "--loudness" => action == EpisodeAction.Assemble,
            _ => false,
        };

    private static EpisodeCommandArguments Help(string error) =>
        new(
            EpisodeAction.Help,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            error,
            SceneId: null);
}
