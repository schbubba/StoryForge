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
    string? Error)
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
                Error: null);
        }

        var action = args[1] switch
        {
            "outline" => EpisodeAction.Outline,
            "show" => EpisodeAction.Show,
            "approve" => EpisodeAction.Approve,
            "reject" => EpisodeAction.Reject,
            "plan" => EpisodeAction.Plan,
            _ => EpisodeAction.Help,
        };

        if (action == EpisodeAction.Help)
        {
            return Help($"Unknown episode action '{args[1]}'.");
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

        for (var index = 2; index < args.Count; index++)
        {
            var argument = args[index];
            if (!IsAllowed(action, argument))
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
            }
        }

        if (action == EpisodeAction.Outline && briefPath is null)
        {
            return Help("Option '--brief' is required for 'episode outline'.");
        }

        if (action != EpisodeAction.Outline && id is null)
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
            Error: null);
    }

    private static bool IsAllowed(EpisodeAction action, string argument) =>
        argument switch
        {
            "--brief" => action == EpisodeAction.Outline,
            "--id" => action != EpisodeAction.Outline,
            "--drafts" => true,
            "--project" => true,
            "--episode" => action == EpisodeAction.Outline,
            "--projects" => true,
            "--provider" => action == EpisodeAction.Outline,
            "--model" => action == EpisodeAction.Outline,
            "--approver" => action is EpisodeAction.Approve or EpisodeAction.Reject,
            "--notes" => action is EpisodeAction.Approve or EpisodeAction.Reject,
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
            error);
}
