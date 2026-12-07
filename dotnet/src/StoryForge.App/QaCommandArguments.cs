namespace StoryForge.App;

/// <summary>One action of the QA command family.</summary>
public enum QaAction
{
    Help = 0,
    Report,
    List,
    Judge,
}

/// <summary>Parsed arguments for the <c>qa</c> command family.</summary>
public sealed record QaCommandArguments(
    QaAction Action,
    string? Id,
    string? SceneId,
    string? DraftsPath,
    string? ProjectId,
    string? ProjectsPath,
    string? Error,
    string? ProviderId = null,
    string? ModelId = null)
{
    public static QaCommandArguments Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (args.Count < 2 || args[0] != "qa")
        {
            return Help("A QA action is required: report, list or judge.");
        }

        if (args[1] is "--help" or "-h")
        {
            return ShowHelp();
        }

        var action = args[1] switch
        {
            "report" => QaAction.Report,
            "list" => QaAction.List,
            "judge" => QaAction.Judge,
            _ => QaAction.Help,
        };
        if (action == QaAction.Help)
        {
            return Help($"Unknown QA action '{args[1]}'.");
        }

        string? id = null;
        string? sceneId = null;
        string? draftsPath = null;
        string? projectId = null;
        string? projectsPath = null;
        string? providerId = null;
        string? modelId = null;

        var allowsInferenceTarget = action == QaAction.Judge;
        for (var index = 2; index < args.Count; index++)
        {
            var argument = args[index];
            if (argument is not ("--id" or "--scene" or "--drafts" or "--project"
                    or "--projects" or "--provider" or "--model")
                || (argument == "--scene" && action is not (QaAction.Report or QaAction.Judge))
                || ((argument is "--provider" or "--model") && !allowsInferenceTarget))
            {
                return Help($"Unknown argument '{argument}' for 'qa {args[1]}'.");
            }

            if (index + 1 >= args.Count || string.IsNullOrWhiteSpace(args[index + 1]))
            {
                return Help($"Option '{argument}' needs a value.");
            }

            var value = args[++index];
            switch (argument)
            {
                case "--id":
                    id = value;
                    break;
                case "--scene":
                    sceneId = value;
                    break;
                case "--drafts":
                    draftsPath = value;
                    break;
                case "--project":
                    projectId = value;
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
            }
        }

        if (id is null)
        {
            return Help($"Option '--id' is required for 'qa {args[1]}'.");
        }

        if (projectId is not null && draftsPath is not null)
        {
            return Help("Options '--project' and '--drafts' cannot be used together.");
        }

        if (projectsPath is not null && projectId is null)
        {
            return Help("Option '--projects' requires '--project'.");
        }

        return new QaCommandArguments(
            action, id, sceneId, draftsPath, projectId, projectsPath, Error: null,
            providerId, modelId);
    }

    private static QaCommandArguments Help(string error) =>
        new(QaAction.Help, null, null, null, null, null, error);

    private static QaCommandArguments ShowHelp() =>
        new(QaAction.Help, null, null, null, null, null, Error: null);
}
