namespace StoryForge.App;

/// <summary>Which workflow package action the process was asked to run.</summary>
public enum WorkflowAction
{
    Help = 0,
    List,
    Validate,
    Types,
    Run,
    Runs,
    Approve,
    Cancel,
    Season,
    Batch,
    Artifacts,
}

/// <summary>Parsed command line for <c>StoryForge.App workflow</c>.</summary>
public sealed record WorkflowCommandArguments(
    WorkflowAction Action,
    string Directory = "workflows",
    string? Error = null,
    string? PackageId = null,
    string? PackageVersion = null,
    string? InputsPath = null,
    string? OutPath = null,
    string? Provider = null,
    string? Model = null,
    string DataDirectory = "data",
    string? RunId = null,
    string? StepId = null,
    string? Decision = null,
    string? Note = null,
    string Actor = "local",
    int? Episodes = null,
    int Limit = 50,
    string? ProjectId = null)
{
    public static WorkflowCommandArguments Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (args.Count < 2 || args[1] is "--help" or "-h")
        {
            return new WorkflowCommandArguments(WorkflowAction.Help);
        }

        var action = args[1] switch
        {
            "list" => WorkflowAction.List,
            "validate" => WorkflowAction.Validate,
            "types" => WorkflowAction.Types,
            "run" => WorkflowAction.Run,
            "runs" => WorkflowAction.Runs,
            "approve" => WorkflowAction.Approve,
            "cancel" => WorkflowAction.Cancel,
            "season" => WorkflowAction.Season,
            "batch" => WorkflowAction.Batch,
            "artifacts" => WorkflowAction.Artifacts,
            _ => WorkflowAction.Help,
        };
        if (action == WorkflowAction.Help)
        {
            return Invalid($"Unknown workflow command '{args[1]}'.");
        }

        if (action == WorkflowAction.Types)
        {
            return args.Count == 2
                ? new WorkflowCommandArguments(WorkflowAction.Types)
                : Invalid($"Unknown option '{args[2]}'.");
        }

        return action switch
        {
            WorkflowAction.Run => ParseRun(args),
            WorkflowAction.Runs => ParseRuns(args),
            WorkflowAction.Approve => ParseApprove(args),
            WorkflowAction.Cancel => ParseCancel(args),
            WorkflowAction.Season => ParseSeason(args, WorkflowAction.Season),
            WorkflowAction.Batch => ParseSeason(args, WorkflowAction.Batch),
            WorkflowAction.Artifacts => ParseArtifacts(args),
            _ => ParseDirectoryAction(args),
        };
    }

    private static WorkflowCommandArguments ParseDirectoryAction(IReadOnlyList<string> args)
    {
        var action = args[1] == "list" ? WorkflowAction.List : WorkflowAction.Validate;
        var directory = "workflows";
        var error = ParseOptions(args, 2, new Dictionary<string, Action<string>>(StringComparer.Ordinal)
        {
            ["--workflows"] = value => directory = value,
        });
        return error is not null
            ? Invalid(error)
            : new WorkflowCommandArguments(action, directory);
    }

    private static WorkflowCommandArguments ParseRun(IReadOnlyList<string> args)
    {
        var result = new WorkflowCommandArguments(WorkflowAction.Run);
        var error = ParseOptions(
            args,
            2,
            new Dictionary<string, Action<string>>(StringComparer.Ordinal)
            {
                ["--workflows"] = value => result = result with { Directory = value },
                ["--id"] = value => result = result with { PackageId = value },
                ["--version"] = value => result = result with { PackageVersion = value },
                ["--inputs"] = value => result = result with { InputsPath = value },
                ["--out"] = value => result = result with { OutPath = value },
                ["--provider"] = value => result = result with { Provider = value },
                ["--model"] = value => result = result with { Model = value },
                ["--data"] = value => result = result with { DataDirectory = value },
                ["--project"] = value => result = result with { ProjectId = value },
            });
        if (error is not null)
        {
            return Invalid(error);
        }

        result = result with { PackageVersion = result.PackageVersion ?? "1.0.0" };
        if (string.IsNullOrWhiteSpace(result.PackageId))
        {
            return Invalid("Option '--id' is required for 'workflow run'.");
        }

        if (string.IsNullOrWhiteSpace(result.ProjectId))
        {
            return Invalid(
                "Option '--project' is required. Copy a project id from the Projects page.");
        }

        if (string.IsNullOrWhiteSpace(result.InputsPath))
        {
            return Invalid("Option '--inputs' is required for 'workflow run'.");
        }

        return result;
    }

    private static WorkflowCommandArguments ParseRuns(IReadOnlyList<string> args)
    {
        var result = new WorkflowCommandArguments(WorkflowAction.Runs);
        var error = ParseOptions(
            args,
            2,
            new Dictionary<string, Action<string>>(StringComparer.Ordinal)
            {
                ["--data"] = value => result = result with { DataDirectory = value },
                ["--limit"] = value =>
                {
                    if (!int.TryParse(value, out var limit) || limit is < 1 or > 500)
                    {
                        throw new ArgumentException("--limit must be between 1 and 500.");
                    }

                    result = result with { Limit = limit };
                },
            });
        return error is not null ? Invalid(error) : result;
    }

    private static WorkflowCommandArguments ParseApprove(IReadOnlyList<string> args)
    {
        var result = new WorkflowCommandArguments(WorkflowAction.Approve);
        if (args.Count < 4 || args[2].StartsWith("--", StringComparison.Ordinal))
        {
            return Invalid("'workflow approve' needs a run id and a step id.");
        }

        result = result with { RunId = args[2], StepId = args[3] };
        var error = ParseOptions(
            args,
            4,
            new Dictionary<string, Action<string>>(StringComparer.Ordinal)
            {
                ["--decision"] = value => result = result with { Decision = value },
                ["--note"] = value => result = result with { Note = value },
                ["--actor"] = value => result = result with { Actor = value },
                ["--data"] = value => result = result with { DataDirectory = value },
            });
        if (error is not null)
        {
            return Invalid(error);
        }

        return string.IsNullOrWhiteSpace(result.Decision)
            ? Invalid("Option '--decision' is required for 'workflow approve'.")
            : result;
    }

    private static WorkflowCommandArguments ParseCancel(IReadOnlyList<string> args)
    {
        var result = new WorkflowCommandArguments(WorkflowAction.Cancel);
        if (args.Count < 3 || args[2].StartsWith("--", StringComparison.Ordinal))
        {
            return Invalid("'workflow cancel' needs a run id.");
        }

        result = result with { RunId = args[2] };
        var error = ParseOptions(
            args,
            3,
            new Dictionary<string, Action<string>>(StringComparer.Ordinal)
            {
                ["--data"] = value => result = result with { DataDirectory = value },
            });
        return error is not null ? Invalid(error) : result;
    }

    private static WorkflowCommandArguments ParseArtifacts(IReadOnlyList<string> args)
    {
        var result = new WorkflowCommandArguments(WorkflowAction.Artifacts);
        if (args.Count < 3 || args[2].StartsWith("--", StringComparison.Ordinal))
        {
            return Invalid("'workflow artifacts' needs a run id.");
        }

        result = result with { RunId = args[2] };
        var error = ParseOptions(
            args,
            3,
            new Dictionary<string, Action<string>>(StringComparer.Ordinal)
            {
                ["--data"] = value => result = result with { DataDirectory = value },
            });
        return error is not null ? Invalid(error) : result;
    }

    private static WorkflowCommandArguments ParseSeason(
        IReadOnlyList<string> args,
        WorkflowAction action)
    {
        var result = new WorkflowCommandArguments(action);
        var error = ParseOptions(
            args,
            2,
            new Dictionary<string, Action<string>>(StringComparer.Ordinal)
            {
                ["--workflows"] = value => result = result with { Directory = value },
                ["--id"] = value => result = result with { PackageId = value },
                ["--version"] = value => result = result with { PackageVersion = value },
                ["--inputs"] = value => result = result with { InputsPath = value },
                ["--out"] = value => result = result with { OutPath = value },
                ["--provider"] = value => result = result with { Provider = value },
                ["--model"] = value => result = result with { Model = value },
                ["--data"] = value => result = result with { DataDirectory = value },
                ["--project"] = value => result = result with { ProjectId = value },
                ["--episodes"] = value =>
                {
                    if (!int.TryParse(value, out var episodes) || episodes < 1)
                    {
                        throw new ArgumentException("--episodes must be a positive integer.");
                    }

                    result = result with { Episodes = episodes };
                },
            });
        if (error is not null)
        {
            return Invalid(error);
        }

        result = result with
        {
            PackageId = result.PackageId ?? "short-drama-production",
            PackageVersion = result.PackageVersion ?? "1.0.0",
        };
        if (string.IsNullOrWhiteSpace(result.ProjectId))
        {
            return Invalid(
                "Option '--project' is required. Copy a project id from the Projects page.");
        }

        return string.IsNullOrWhiteSpace(result.InputsPath)
            ? Invalid("Option '--inputs' is required for 'workflow season'.")
            : result;
    }

    private static string? ParseOptions(
        IReadOnlyList<string> args,
        int start,
        IReadOnlyDictionary<string, Action<string>> options,
        IReadOnlyDictionary<string, Action>? flags = null)
    {
        for (var index = start; index < args.Count; index++)
        {
            var option = args[index];
            if (option is "--help" or "-h")
            {
                return $"Unknown option '{option}' in this position.";
            }

            if (flags is not null && flags.TryGetValue(option, out var flag))
            {
                flag();
                continue;
            }

            if (!options.TryGetValue(option, out var apply))
            {
                return $"Unknown option '{option}'.";
            }

            if (index + 1 >= args.Count)
            {
                return $"Option '{option}' needs a value.";
            }

            var value = args[++index];
            if (string.IsNullOrWhiteSpace(value))
            {
                return $"Option '{option}' needs a non-empty value.";
            }

            try
            {
                apply(value);
            }
            catch (ArgumentException exception)
            {
                return exception.Message;
            }
        }

        return null;
    }

    private static WorkflowCommandArguments Invalid(string message) =>
        new(WorkflowAction.Help, Error: message);
}
