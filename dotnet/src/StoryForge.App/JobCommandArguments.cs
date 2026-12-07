using InferencePlatform.Contracts.Models;

namespace StoryForge.App;

/// <summary>One action of the job command family.</summary>
public enum JobAction
{
    Help = 0,
    Start,
    List,
    Status,
    Cancel,
    Resume,
}

/// <summary>Parsed arguments for the <c>job</c> command family.</summary>
public sealed record JobCommandArguments(
    JobAction Action,
    string? ProjectId,
    string? EpisodeId,
    string? BriefPath,
    string? JobId,
    string? ProjectsPath,
    string? ProviderId,
    string? ModelId,
    string? Error,
    Locality? RequiredLocality = null,
    Locality? PreferredLocality = null,
    SelectionObjective? Objective = null)
{
    public static JobCommandArguments Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (args.Count < 2 || args[0] != "job")
        {
            return Help("A job action is required: start, list, status, cancel or resume.");
        }

        if (args[1] is "--help" or "-h")
        {
            return ShowHelp();
        }

        var action = args[1] switch
        {
            "start" => JobAction.Start,
            "list" => JobAction.List,
            "status" => JobAction.Status,
            "cancel" => JobAction.Cancel,
            "resume" => JobAction.Resume,
            _ => JobAction.Help,
        };
        if (action == JobAction.Help)
        {
            return Help($"Unknown job action '{args[1]}'.");
        }

        string? projectId = null;
        string? episodeId = null;
        string? briefPath = null;
        string? jobId = null;
        string? projectsPath = null;
        string? providerId = null;
        string? modelId = null;
        Locality? requiredLocality = null;
        Locality? preferredLocality = null;
        SelectionObjective? objective = null;

        var allowsBrief = action == JobAction.Start;
        var allowsEpisode = action == JobAction.Start;
        var allowsJobId = action is JobAction.Status or JobAction.Cancel or JobAction.Resume;
        var allowsTarget = action is JobAction.Start or JobAction.Resume;
        var allowsProjects = action != JobAction.Help;

        for (var index = 2; index < args.Count; index++)
        {
            var argument = args[index];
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

            if (argument is not ("--project" or "--projects" or "--episode" or "--brief"
                    or "--id" or "--provider" or "--model")
                || (argument == "--brief" && !allowsBrief)
                || (argument == "--episode" && !allowsEpisode)
                || (argument == "--id" && !allowsJobId)
                || ((argument is "--provider" or "--model") && !allowsTarget)
                || (argument == "--projects" && !allowsProjects))
            {
                return Help($"Unknown argument '{argument}' for 'job {args[1]}'.");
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
                case "--brief":
                    briefPath = value;
                    break;
                case "--id":
                    jobId = value;
                    break;
                case "--provider":
                    providerId = value;
                    break;
                case "--model":
                    modelId = value;
                    break;
            }
        }

        if (projectId is null)
        {
            return Help($"Option '--project' is required for 'job {args[1]}'.");
        }

        if (action == JobAction.Start && briefPath is null)
        {
            return Help("'job start' requires '--brief'.");
        }

        if (allowsJobId && jobId is null)
        {
            return Help($"Option '--id' is required for 'job {args[1]}'.");
        }

        if (LocalityArguments.Validate(requiredLocality, preferredLocality) is { } error)
        {
            return Help(error);
        }

        return new JobCommandArguments(
            action,
            projectId,
            episodeId,
            briefPath,
            jobId,
            projectsPath,
            providerId,
            modelId,
            Error: null,
            RequiredLocality: requiredLocality,
            PreferredLocality: preferredLocality,
            Objective: objective);
    }

    private static JobCommandArguments Help(string error) =>
        new(JobAction.Help, null, null, null, null, null, null, null, error);

    private static JobCommandArguments ShowHelp() =>
        new(JobAction.Help, null, null, null, null, null, null, null, Error: null);
}
