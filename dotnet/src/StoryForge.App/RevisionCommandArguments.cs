using InferencePlatform.Contracts.Models;

namespace StoryForge.App;

/// <summary>One action of the revision command family.</summary>
public enum RevisionAction
{
    Help = 0,
    Request,
    List,
    Show,
    Accept,
    Reject,
    Rollback,
    Repair,
}

/// <summary>Parsed arguments for the <c>revision</c> command family.</summary>
public sealed record RevisionCommandArguments(
    RevisionAction Action,
    string? ProjectId,
    string? ArtifactId,
    int? Version,
    string? RevisionId,
    string? Instruction,
    string? Author,
    string? Reason,
    string? Reviewer,
    string? Notes,
    string? ProjectsPath,
    string? Error,
    string? ProviderId = null,
    string? ModelId = null,
    bool DiscardPendingDecision = false,
    Locality? RequiredLocality = null,
    Locality? PreferredLocality = null,
    SelectionObjective? Objective = null)
{
    public static RevisionCommandArguments Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (args.Count < 2 || args[0] != "revision")
        {
            return Help(
                "A revision action is required: request, list, show, accept, reject, "
                + "rollback or repair.");
        }

        if (args[1] is "--help" or "-h")
        {
            return ShowHelp();
        }

        var action = args[1] switch
        {
            "request" => RevisionAction.Request,
            "list" => RevisionAction.List,
            "show" => RevisionAction.Show,
            "accept" => RevisionAction.Accept,
            "reject" => RevisionAction.Reject,
            "rollback" => RevisionAction.Rollback,
            "repair" => RevisionAction.Repair,
            _ => RevisionAction.Help,
        };
        if (action == RevisionAction.Help)
        {
            return Help($"Unknown revision action '{args[1]}'.");
        }

        string? projectId = null;
        string? artifactId = null;
        int? version = null;
        string? revisionId = null;
        string? instruction = null;
        string? author = null;
        string? reason = null;
        string? reviewer = null;
        string? notes = null;
        string? projectsPath = null;
        string? providerId = null;
        string? modelId = null;
        Locality? requiredLocality = null;
        Locality? preferredLocality = null;
        SelectionObjective? objective = null;
        var discardPendingDecision = false;

        var allowsTarget = action == RevisionAction.Request;
        var allowsRevisionId = action is RevisionAction.Show or RevisionAction.Accept
            or RevisionAction.Reject or RevisionAction.Rollback;
        var allowsDecision = action is RevisionAction.Accept or RevisionAction.Reject
            or RevisionAction.Rollback;
        var allowsProvider = action == RevisionAction.Request;

        for (var index = 2; index < args.Count; index++)
        {
            var argument = args[index];
            if (argument == "--policy")
            {
                if (!allowsProvider)
                {
                    return Help($"Unknown argument '{argument}' for 'revision {args[1]}'.");
                }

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
                if (!allowsProvider)
                {
                    return Help($"Unknown argument '{argument}' for 'revision {args[1]}'.");
                }

                continue;
            }

            if (argument == "--discard-pending")
            {
                if (action != RevisionAction.Repair)
                {
                    return Help($"Unknown argument '{argument}' for 'revision {args[1]}'.");
                }

                discardPendingDecision = true;
                continue;
            }

            if (argument is not ("--project" or "--projects" or "--artifact" or "--version"
                    or "--id" or "--instruction" or "--author" or "--reason" or "--reviewer"
                    or "--notes" or "--provider" or "--model")
                || ((argument is "--artifact" or "--version" or "--instruction"
                        or "--author" or "--reason") && !allowsTarget)
                || (argument == "--id" && !allowsRevisionId)
                || ((argument is "--reviewer" or "--notes") && !allowsDecision)
                || ((argument is "--provider" or "--model") && !allowsProvider))
            {
                return Help($"Unknown argument '{argument}' for 'revision {args[1]}'.");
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
                case "--artifact":
                    artifactId = value;
                    break;
                case "--version":
                    if (!NumericArguments.TryParseInteger(value, out var parsedVersion)
                        || parsedVersion < 1)
                    {
                        return Help("Option '--version' needs a positive integer.");
                    }

                    version = parsedVersion;
                    break;
                case "--id":
                    revisionId = value;
                    break;
                case "--instruction":
                    instruction = value;
                    break;
                case "--author":
                    author = value;
                    break;
                case "--reason":
                    reason = value;
                    break;
                case "--reviewer":
                    reviewer = value;
                    break;
                case "--notes":
                    notes = value;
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
            return Help($"Option '--project' is required for 'revision {args[1]}'.");
        }

        if (allowsTarget
            && (artifactId is null || version is null || instruction is null
                || author is null || reason is null))
        {
            return Help(
                "'revision request' requires '--artifact', '--version', '--instruction', "
                + "'--author' and '--reason'.");
        }

        if (allowsRevisionId && revisionId is null)
        {
            return Help($"Option '--id' is required for 'revision {args[1]}'.");
        }

        if (allowsDecision && reviewer is null)
        {
            return Help($"Option '--reviewer' is required for 'revision {args[1]}'.");
        }

        if (action == RevisionAction.Reject && notes is null)
        {
            return Help("'revision reject' requires '--notes'.");
        }

        if (LocalityArguments.Validate(requiredLocality, preferredLocality) is { } error)
        {
            return Help(error);
        }

        return new RevisionCommandArguments(
            action,
            projectId,
            artifactId,
            version,
            revisionId,
            instruction,
            author,
            reason,
            reviewer,
            notes,
            projectsPath,
            Error: null,
            providerId,
            modelId,
            discardPendingDecision,
            requiredLocality,
            preferredLocality,
            objective);
    }

    private static RevisionCommandArguments Help(string error) =>
        new(
            RevisionAction.Help,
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

    private static RevisionCommandArguments ShowHelp() =>
        new(
            RevisionAction.Help,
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
