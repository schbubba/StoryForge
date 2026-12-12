using StoryForge.ShortDrama.Jobs;

using InferencePlatform.Contracts.Models;

namespace StoryForge.App;

/// <summary>One action of the batch command family.</summary>
public enum BatchAction
{
    Help = 0,
    Start,
    Status,
    List,
    Resume,
}

/// <summary>Parsed arguments for the <c>batch</c> command family.</summary>
public sealed record BatchCommandArguments(
    BatchAction Action,
    string? ProjectId,
    string? ManifestPath,
    string? BatchId,
    int Concurrency,
    string? ProjectsPath,
    string? ProviderId,
    string? ModelId,
    string QaSample,
    int QaSampleSeed,
    string? Error,
    Locality? RequiredLocality = null,
    Locality? PreferredLocality = null,
    SelectionObjective? Objective = null)
{
    public static BatchCommandArguments Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (args.Count < 2 || args[0] != "batch")
        {
            return Help("A batch action is required: start, resume, status or list.");
        }

        if (args[1] is "--help" or "-h")
        {
            return ShowHelp();
        }

        var action = args[1] switch
        {
            "start" => BatchAction.Start,
            "status" => BatchAction.Status,
            "list" => BatchAction.List,
            "resume" => BatchAction.Resume,
            _ => BatchAction.Help,
        };
        if (action == BatchAction.Help)
        {
            return Help($"Unknown batch action '{args[1]}'.");
        }

        string? projectId = null;
        string? manifestPath = null;
        string? batchId = null;
        var concurrency = 2;
        string? projectsPath = null;
        string? providerId = null;
        string? modelId = null;
        var qaSample = "none";
        var qaSampleSeed = 0;
        Locality? requiredLocality = null;
        Locality? preferredLocality = null;
        SelectionObjective? objective = null;

        var allowsManifest = action == BatchAction.Start;
        var allowsConcurrency = action == BatchAction.Start;
        var allowsTarget = action is BatchAction.Start or BatchAction.Resume;
        var allowsSampling = action == BatchAction.Start;
        var allowsBatchId = action is BatchAction.Status or BatchAction.Resume;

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

            if (argument is not ("--project" or "--projects" or "--manifest" or "--id"
                    or "--concurrency" or "--provider" or "--model" or "--qa-sample"
                    or "--sample-seed")
                || (argument == "--manifest" && !allowsManifest)
                || (argument == "--concurrency" && !allowsConcurrency)
                || ((argument is "--provider" or "--model") && !allowsTarget)
                || ((argument is "--qa-sample" or "--sample-seed") && !allowsSampling)
                || (argument == "--id" && !allowsBatchId))
            {
                return Help($"Unknown argument '{argument}' for 'batch {args[1]}'.");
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
                case "--manifest":
                    manifestPath = value;
                    break;
                case "--id":
                    batchId = value;
                    break;
                case "--concurrency":
                    if (!NumericArguments.TryParseInteger(value, out concurrency) || concurrency < 1)
                    {
                        return Help("Option '--concurrency' needs a positive integer.");
                    }

                    break;
                case "--provider":
                    providerId = value;
                    break;
                case "--model":
                    modelId = value;
                    break;
                case "--qa-sample":
                    qaSample = value;
                    break;
                case "--sample-seed":
                    if (!NumericArguments.TryParseInteger(value, out qaSampleSeed))
                    {
                        return Help("Option '--sample-seed' needs an integer.");
                    }

                    break;
            }
        }

        if (projectId is null)
        {
            return Help($"Option '--project' is required for 'batch {args[1]}'.");
        }

        if (action == BatchAction.Start && manifestPath is null)
        {
            return Help("'batch start' requires '--manifest'.");
        }

        if (allowsBatchId && batchId is null)
        {
            return Help($"Option '--id' is required for 'batch {args[1]}'.");
        }

        if (allowsSampling)
        {
            try
            {
                _ = QaSamplingPlan.Parse(qaSample);
            }
            catch (FormatException exception)
            {
                return Help(exception.Message);
            }
        }

        if (LocalityArguments.Validate(requiredLocality, preferredLocality) is { } error)
        {
            return Help(error);
        }

        return new BatchCommandArguments(
            action,
            projectId,
            manifestPath,
            batchId,
            concurrency,
            projectsPath,
            providerId,
            modelId,
            qaSample,
            qaSampleSeed,
            Error: null,
            RequiredLocality: requiredLocality,
            PreferredLocality: preferredLocality,
            Objective: objective);
    }

    private static BatchCommandArguments Help(string error) =>
        new(
            BatchAction.Help,
            null,
            null,
            null,
            Concurrency: 0,
            null,
            null,
            null,
            "none",
            0,
            error);

    private static BatchCommandArguments ShowHelp() =>
        new(
            BatchAction.Help,
            null,
            null,
            null,
            Concurrency: 0,
            null,
            null,
            null,
            "none",
            0,
            Error: null);
}
