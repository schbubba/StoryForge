namespace StoryForge.App;

/// <summary>What the command line asked for.</summary>
public enum DraftInvocationKind
{
    /// <summary>Print usage; <see cref="DraftArguments.Error"/> explains why when it set.</summary>
    Help = 0,

    /// <summary>Draft one episode from <see cref="DraftArguments.BriefPath"/>.</summary>
    Draft,
}

/// <summary>Parsed command line for the drafting host.</summary>
public sealed record DraftArguments(DraftInvocationKind Kind, string? BriefPath, string? Error)
{
    /// <summary>Parses <c>draft --brief &lt;path&gt;</c>, <c>--help</c> and nothing else.</summary>
    public static DraftArguments Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (args.Count == 0)
        {
            return new DraftArguments(DraftInvocationKind.Help, null, "A command is required.");
        }

        if (args[0] is "--help" or "-h")
        {
            return new DraftArguments(DraftInvocationKind.Help, null, null);
        }

        if (args[0] != "draft")
        {
            return new DraftArguments(DraftInvocationKind.Help, null, $"Unknown command '{args[0]}'.");
        }

        string? briefPath = null;
        for (var index = 1; index < args.Count; index++)
        {
            var argument = args[index];
            if (argument != "--brief")
            {
                return new DraftArguments(DraftInvocationKind.Help, null, $"Unknown argument '{argument}'.");
            }

            if (index + 1 >= args.Count || string.IsNullOrWhiteSpace(args[index + 1]))
            {
                return new DraftArguments(
                    DraftInvocationKind.Help, null, "Option '--brief' needs a file path.");
            }

            briefPath = args[++index];
        }

        return briefPath is null
            ? new DraftArguments(DraftInvocationKind.Help, null, "Option '--brief' is required.")
            : new DraftArguments(DraftInvocationKind.Draft, briefPath, null);
    }
}
