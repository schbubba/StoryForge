using System.Globalization;
using StoryForge.Core.Drafts;

namespace StoryForge.App;

/// <summary>Which command the process was asked to run.</summary>
public enum CommandKind
{
    /// <summary>Print usage; <see cref="CommandArguments.Error"/> explains why when set.</summary>
    Help = 0,

    Draft,

    Doctor,

    Validate,

    Compare,

    Rate,

    ProjectCreate,

    ProjectOpen,

    ProjectList,

    ProjectImport,
}

/// <summary>Parsed command line for the console host.</summary>
public sealed record CommandArguments(
    CommandKind Kind,
    string? BriefPath,
    string? DraftsPath,
    string? RecordId,
    int? Score,
    string? Notes,
    bool Smoke,
    string? ProviderId,
    string? ModelId,
    string? ProjectId,
    string? EpisodeId,
    string? ProjectTitle,
    string? ProjectsPath,
    bool DryRun,
    string? Error)
{
    /// <summary>
    /// Parses the drafting commands, the project commands and <c>--help</c>.
    /// Anything else is a usage error.
    /// </summary>
    public static CommandArguments Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (args.Count == 0)
        {
            return Help("A command is required.");
        }

        if (args[0] is "--help" or "-h")
        {
            return new CommandArguments(
                CommandKind.Help, null, null, null, null, null, false, null, null,
                null, null, null, null, false, null);
        }

        if (args[0] == "project")
        {
            return ParseProject(args);
        }

        var kind = args[0] switch
        {
            "draft" => CommandKind.Draft,
            "doctor" => CommandKind.Doctor,
            "validate" => CommandKind.Validate,
            "compare" => CommandKind.Compare,
            "rate" => CommandKind.Rate,
            _ => (CommandKind?)null,
        };

        if (kind is null)
        {
            return Help($"Unknown command '{args[0]}'.");
        }

        string? briefPath = null;
        string? draftsPath = null;
        string? recordId = null;
        string? notes = null;
        int? score = null;
        string? providerId = null;
        string? modelId = null;
        string? projectId = null;
        string? episodeId = null;
        string? projectsPath = null;
        var smoke = false;

        for (var index = 1; index < args.Count; index++)
        {
            var argument = args[index];
            if (!IsAllowed(kind.Value, argument))
            {
                return Help($"Unknown argument '{argument}' for '{args[0]}'.");
            }

            if (argument == "--smoke")
            {
                smoke = true;
                continue;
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
                case "--provider":
                    providerId = value;
                    break;
                case "--model":
                    modelId = value;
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
                case "--id":
                    recordId = value;
                    break;
                case "--notes":
                    notes = value;
                    break;
                case "--score" when int.TryParse(
                    value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                    && parsed is >= DraftRating.MinScore and <= DraftRating.MaxScore:
                    score = parsed;
                    break;
                case "--score":
                    return Help(
                        $"Option '--score' must be an integer from "
                        + $"{DraftRating.MinScore} to {DraftRating.MaxScore}.");
            }
        }

        if ((kind.Value == CommandKind.Draft || kind.Value == CommandKind.Validate)
            && briefPath is null)
        {
            return Help("Option '--brief' is required.");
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

        if (kind.Value == CommandKind.Rate && recordId is null)
        {
            return Help("Option '--id' is required.");
        }

        if (kind.Value == CommandKind.Rate && score is null)
        {
            return Help("Option '--score' is required.");
        }

        return new CommandArguments(
            kind.Value, briefPath, draftsPath, recordId, score, notes, smoke,
            providerId, modelId, projectId, episodeId, null, projectsPath, false, null);
    }

    private static CommandArguments ParseProject(IReadOnlyList<string> args)
    {
        if (args.Count < 2)
        {
            return Help("A project subcommand is required: create, open, list, show or import.");
        }

        var kind = args[1] switch
        {
            "create" => CommandKind.ProjectCreate,
            "open" or "show" => CommandKind.ProjectOpen,
            "list" => CommandKind.ProjectList,
            "import" => CommandKind.ProjectImport,
            _ => (CommandKind?)null,
        };

        if (kind is null)
        {
            return Help($"Unknown project subcommand '{args[1]}'.");
        }

        string? projectId = null;
        string? projectTitle = null;
        string? draftsPath = null;
        string? projectsPath = null;
        var dryRun = false;

        for (var index = 2; index < args.Count; index++)
        {
            var argument = args[index];
            if (!IsAllowedProject(kind.Value, argument))
            {
                return Help($"Unknown argument '{argument}' for 'project {args[1]}'.");
            }

            if (argument == "--dry-run")
            {
                dryRun = true;
                continue;
            }

            if (index + 1 >= args.Count || string.IsNullOrWhiteSpace(args[index + 1]))
            {
                return Help($"Option '{argument}' needs a value.");
            }

            var value = args[++index];
            switch (argument)
            {
                case "--id":
                    projectId = value;
                    break;
                case "--title":
                    projectTitle = value;
                    break;
                case "--drafts":
                    draftsPath = value;
                    break;
                case "--projects":
                    projectsPath = value;
                    break;
            }
        }

        if (kind.Value != CommandKind.ProjectList && projectId is null)
        {
            return Help("Option '--id' is required.");
        }

        if (kind.Value == CommandKind.ProjectCreate && projectTitle is null)
        {
            return Help("Option '--title' is required.");
        }

        if (kind.Value == CommandKind.ProjectImport)
        {
            if (draftsPath is null)
            {
                return Help("Option '--drafts' is required.");
            }

            if (!dryRun)
            {
                return Help(
                    "Option '--dry-run' is required; actual import is not implemented yet.");
            }
        }

        return new CommandArguments(
            kind.Value, null, draftsPath, null, null, null, false, null, null,
            projectId, null, projectTitle, projectsPath, dryRun, null);
    }

    private static bool IsAllowed(CommandKind kind, string argument) => kind switch
    {
        CommandKind.Draft => argument is "--brief" or "--drafts" or "--provider"
            or "--model" or "--project" or "--episode" or "--projects",
        CommandKind.Doctor => argument is "--brief" or "--smoke" or "--provider" or "--model",
        CommandKind.Validate => argument is "--brief" or "--project" or "--episode"
            or "--projects",
        CommandKind.Compare => argument is "--drafts",
        CommandKind.Rate => argument is "--id" or "--score" or "--notes" or "--drafts",
        _ => false,
    };

    private static bool IsAllowedProject(CommandKind kind, string argument) => kind switch
    {
        CommandKind.ProjectCreate => argument is "--id" or "--title" or "--projects",
        CommandKind.ProjectOpen => argument is "--id" or "--projects",
        CommandKind.ProjectList => argument is "--projects",
        CommandKind.ProjectImport => argument is "--id" or "--drafts" or "--dry-run" or "--projects",
        _ => false,
    };

    private static CommandArguments Help(string error) =>
        new(CommandKind.Help, null, null, null, null, null, false, null, null,
            null, null, null, null, false, error);
}
