namespace StoryForge.App;

/// <summary>One action of the <c>music</c> command family.</summary>
public enum MusicAction
{
    Help = 0,
    Plan,
    Cues,
    Render,
}

/// <summary>Parsed arguments for the <c>music</c> command family.</summary>
public sealed record MusicCommandArguments(
    MusicAction Action,
    string? ProjectId,
    string? ProjectsPath,
    string? EpisodeId,
    string? OutlineId,
    string? CueId,
    bool AllCues,
    string? Engine,
    string? Error)
{
    /// <summary>Parses one <c>music</c> command.</summary>
    public static MusicCommandArguments Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (args.Count < 2 || args[0] != "music")
        {
            return Help("A music action is required.");
        }

        if (args[1] is "--help" or "-h")
        {
            return Help(error: null);
        }

        MusicAction action = args[1] switch
        {
            "plan" => MusicAction.Plan,
            "cues" => MusicAction.Cues,
            "render" => MusicAction.Render,
            _ => MusicAction.Help,
        };
        if (action == MusicAction.Help)
        {
            return Help(
                $"Unknown music action '{args[1]}'. Use plan, cues or render.");
        }

        string? projectId = null;
        string? projectsPath = null;
        string? episodeId = null;
        string? outlineId = null;
        string? cueId = null;
        string? engine = null;
        var allCues = false;

        for (var index = 2; index < args.Count; index++)
        {
            var argument = args[index];
            if (argument == "--all")
            {
                allCues = true;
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
                    cueId = value;
                    break;
                case "--engine":
                    engine = value;
                    break;
                default:
                    return Help($"Unknown argument '{argument}' for 'music {args[1]}'.");
            }
        }

        if (projectId is null)
        {
            return Help("Option '--project' is required for 'music'.");
        }

        if (outlineId is null)
        {
            return Help("Option '--outline' is required for 'music'.");
        }

        if (action == MusicAction.Render && allCues == (cueId is not null))
        {
            return Help(
                "Specify exactly one of '--cue <cue-id>' or '--all' for 'music render'.");
        }

        return new MusicCommandArguments(
            action,
            projectId,
            projectsPath,
            episodeId,
            outlineId,
            cueId,
            allCues,
            engine,
            Error: null);
    }

    private static MusicCommandArguments Help(string? error) =>
        new(
            MusicAction.Help,
            null,
            null,
            null,
            null,
            null,
            false,
            null,
            error);
}
