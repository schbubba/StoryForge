using StoryForge.ShortDrama.Qa;

using InferencePlatform.Contracts.Models;

namespace StoryForge.App;

/// <summary>One action of the QA command family.</summary>
public enum QaAction
{
    Help = 0,
    Report,
    List,
    Judge,
    Calibrate,
    Rate,
    Review,
    Status,
    Gate,
    Continuity,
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
    string? ModelId = null,
    int MinimumSamples = QaCalibrationReport.DefaultMinimumSamples,
    int? Score = null,
    string? Notes = null,
    QaReviewDecision? ReviewDecision = null,
    string? Reviewer = null,
    bool UseAi = false,
    Locality? RequiredLocality = null,
    Locality? PreferredLocality = null,
    SelectionObjective? Objective = null)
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
            "calibrate" => QaAction.Calibrate,
            "rate" => QaAction.Rate,
            "review" => QaAction.Review,
            "status" => QaAction.Status,
            "gate" => QaAction.Gate,
            "continuity" => QaAction.Continuity,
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
        var minimumSamples = QaCalibrationReport.DefaultMinimumSamples;
        int? score = null;
        string? notes = null;
        QaReviewDecision? reviewDecision = null;
        string? reviewer = null;
        var useAi = false;
        Locality? requiredLocality = null;
        Locality? preferredLocality = null;
        SelectionObjective? objective = null;

        var allowsInferenceTarget = action is QaAction.Judge or QaAction.Continuity;
        var allowsMinimumSamples = action == QaAction.Calibrate;
        var allowsRating = action == QaAction.Rate;
        var allowsReview = action == QaAction.Review;
        var allowsNotes = allowsRating || allowsReview;
        var allowsAi = action == QaAction.Continuity;
        for (var index = 2; index < args.Count; index++)
        {
            var argument = args[index];
            if (argument == "--policy")
            {
                if (!allowsInferenceTarget)
                {
                    return Help($"Unknown argument '{argument}' for 'qa {args[1]}'.");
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
                if (!allowsInferenceTarget)
                {
                    return Help($"Unknown argument '{argument}' for 'qa {args[1]}'.");
                }

                continue;
            }

            if (argument == "--ai")
            {
                if (!allowsAi)
                {
                    return Help($"Unknown argument '{argument}' for 'qa {args[1]}'.");
                }

                useAi = true;
                continue;
            }

            if (argument is not ("--id" or "--scene" or "--drafts" or "--project"
                    or "--projects" or "--provider" or "--model" or "--min-samples"
                    or "--score" or "--notes" or "--decision" or "--reviewer")
                || (argument == "--scene"
                    && action is not (QaAction.Report or QaAction.Judge or QaAction.Rate
                        or QaAction.Review or QaAction.Status or QaAction.Gate
                        or QaAction.Continuity))
                || ((argument is "--provider" or "--model") && !allowsInferenceTarget)
                || (argument == "--min-samples" && !allowsMinimumSamples)
                || (argument == "--score" && !allowsRating)
                || (argument == "--notes" && !allowsNotes)
                || ((argument is "--decision" or "--reviewer") && !allowsReview))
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
                case "--min-samples":
                    if (!NumericArguments.TryParseInteger(value, out minimumSamples)
                        || minimumSamples < 1)
                    {
                        return Help("Option '--min-samples' needs a positive integer.");
                    }

                    break;
                case "--score":
                    if (!NumericArguments.TryParseInteger(value, out var parsedScore)
                        || parsedScore is < 1 or > 5)
                    {
                        return Help("Option '--score' needs an integer from 1 to 5.");
                    }

                    score = parsedScore;
                    break;
                case "--notes":
                    notes = value;
                    break;
                case "--decision":
                    reviewDecision = value switch
                    {
                        "approve" or "approved" => QaReviewDecision.Approved,
                        "reject" or "rejected" => QaReviewDecision.Rejected,
                        "revision" or "request-revision" => QaReviewDecision.RevisionRequested,
                        _ => null,
                    };
                    if (reviewDecision is null)
                    {
                        return Help(
                            "Option '--decision' must be approve, reject or revision.");
                    }

                    break;
                case "--reviewer":
                    reviewer = value;
                    break;
            }
        }

        if (id is null && action != QaAction.Calibrate)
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

        if (action == QaAction.Rate && score is null)
        {
            return Help("Option '--score' is required for 'qa rate'.");
        }

        if (action == QaAction.Review && (reviewDecision is null || reviewer is null))
        {
            return Help("'qa review' requires '--decision' and '--reviewer'.");
        }

        if (LocalityArguments.Validate(requiredLocality, preferredLocality) is { } error)
        {
            return Help(error);
        }

        return new QaCommandArguments(
            action, id, sceneId, draftsPath, projectId, projectsPath, Error: null,
            providerId, modelId, minimumSamples, score, notes, reviewDecision, reviewer,
            useAi, requiredLocality, preferredLocality, objective);
    }

    private static QaCommandArguments Help(string error) =>
        new(QaAction.Help, null, null, null, null, null, error);

    private static QaCommandArguments ShowHelp() =>
        new(QaAction.Help, null, null, null, null, null, Error: null);
}
