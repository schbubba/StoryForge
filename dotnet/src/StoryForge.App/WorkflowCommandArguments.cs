namespace StoryForge.App;

/// <summary>Which workflow package action the process was asked to run.</summary>
public enum WorkflowAction
{
    Help = 0,
    List,
    Validate,
    Types,
}

/// <summary>Parsed command line for <c>StoryForge.App workflow</c>.</summary>
public sealed record WorkflowCommandArguments(
    WorkflowAction Action,
    string Directory = "workflows",
    string? Error = null)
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

        var directory = "workflows";
        for (var index = 2; index < args.Count; index++)
        {
            var option = args[index];
            if (option is "--help" or "-h")
            {
                return new WorkflowCommandArguments(WorkflowAction.Help);
            }

            if (option != "--workflows")
            {
                return Invalid($"Unknown option '{option}'.");
            }

            if (index + 1 >= args.Count)
            {
                return Invalid("Option '--workflows' needs a value.");
            }

            directory = args[++index];
            if (string.IsNullOrWhiteSpace(directory))
            {
                return Invalid("Option '--workflows' needs a non-empty value.");
            }
        }

        return new WorkflowCommandArguments(action, directory);
    }

    private static WorkflowCommandArguments Invalid(string message) =>
        new(WorkflowAction.Help, Error: message);
}
