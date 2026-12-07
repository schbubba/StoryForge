namespace StoryForge.App;

/// <summary>One action of the <c>voice</c> command family.</summary>
public enum VoiceAction
{
    Help = 0,
    CastSet,
    CastShow,
    LexiconSet,
    LexiconShow,
    Render,
}

/// <summary>Parsed arguments for the <c>voice</c> command family.</summary>
public sealed record VoiceCommandArguments(
    VoiceAction Action,
    string? ProjectId,
    string? ProjectsPath,
    string? EpisodeId,
    string? OutlineId,
    string? CharacterId,
    string? Engine,
    string? VoiceId,
    double? Rate,
    double? Pitch,
    double? Loudness,
    string? Term,
    string? Replacement,
    string? LineId,
    bool AllLines,
    string? Error)
{
    /// <summary>Parses one <c>voice</c> command.</summary>
    public static VoiceCommandArguments Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (args.Count < 2 || args[0] != "voice")
        {
            return Help("A voice action is required.");
        }

        if (args[1] is "--help" or "-h")
        {
            return Help(error: null);
        }

        VoiceAction action;
        var start = 2;
        switch (args[1])
        {
            case "cast" when args.Count >= 3 && args[2] == "set":
                action = VoiceAction.CastSet;
                start = 3;
                break;
            case "cast" when args.Count >= 3 && args[2] == "show":
                action = VoiceAction.CastShow;
                start = 3;
                break;
            case "lexicon" when args.Count >= 3 && args[2] == "set":
                action = VoiceAction.LexiconSet;
                start = 3;
                break;
            case "lexicon" when args.Count >= 3 && args[2] == "show":
                action = VoiceAction.LexiconShow;
                start = 3;
                break;
            case "render":
                action = VoiceAction.Render;
                break;
            default:
                return Help(
                    $"Unknown voice action '{string.Join(' ', args.Skip(1))}'. "
                    + "Use cast set|show, lexicon set|show or render.");
        }

        string? projectId = null;
        string? projectsPath = null;
        string? episodeId = null;
        string? outlineId = null;
        string? characterId = null;
        string? engine = null;
        string? voiceId = null;
        double? rate = null;
        double? pitch = null;
        double? loudness = null;
        string? term = null;
        string? replacement = null;
        string? lineId = null;
        var allLines = false;

        for (var index = start; index < args.Count; index++)
        {
            var argument = args[index];
            if (argument == "--all")
            {
                allLines = true;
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
                case "--character":
                    characterId = value;
                    break;
                case "--engine":
                    engine = value;
                    break;
                case "--voice":
                    voiceId = value;
                    break;
                case "--rate":
                    if (!double.TryParse(
                        value,
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out var parsedRate))
                    {
                        return Help("Option '--rate' needs a number.");
                    }

                    rate = parsedRate;
                    break;
                case "--pitch":
                    if (!double.TryParse(
                        value,
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out var parsedPitch))
                    {
                        return Help("Option '--pitch' needs a number.");
                    }

                    pitch = parsedPitch;
                    break;
                case "--loudness":
                    if (!double.TryParse(
                        value,
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out var parsedLoudness))
                    {
                        return Help("Option '--loudness' needs a number.");
                    }

                    loudness = parsedLoudness;
                    break;
                case "--term":
                    term = value;
                    break;
                case "--replacement":
                    replacement = value;
                    break;
                case "--line":
                    lineId = value;
                    break;
                default:
                    return Help($"Unknown argument '{argument}' for 'voice {args[1]}'.");
            }
        }

        if (projectId is null)
        {
            return Help("Option '--project' is required for 'voice'.");
        }

        if (projectsPath is not null && projectId is null)
        {
            return Help("Option '--projects' requires '--project'.");
        }

        if (action == VoiceAction.CastSet
            && (characterId is null || engine is null || voiceId is null))
        {
            return Help(
                "'voice cast set' needs --character, --engine and --voice.");
        }

        if (action == VoiceAction.LexiconSet && (term is null || replacement is null))
        {
            return Help("'voice lexicon set' needs --term and --replacement.");
        }

        if (action == VoiceAction.Render)
        {
            if (outlineId is null)
            {
                return Help("Option '--outline' is required for 'voice render'.");
            }

            if (allLines == (lineId is not null))
            {
                return Help(
                    "Specify exactly one of '--line <line-id>' or '--all' for "
                    + "'voice render'.");
            }
        }

        return new VoiceCommandArguments(
            action,
            projectId,
            projectsPath,
            episodeId,
            outlineId,
            characterId,
            engine,
            voiceId,
            rate,
            pitch,
            loudness,
            term,
            replacement,
            lineId,
            allLines,
            Error: null);
    }

    private static VoiceCommandArguments Help(string? error) =>
        new(
            VoiceAction.Help,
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
            null,
            null,
            null,
            false,
            error);
}
