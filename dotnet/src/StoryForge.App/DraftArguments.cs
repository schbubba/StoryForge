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
public sealed record DraftArguments(
    DraftInvocationKind Kind,
    string? BriefPath,
    string? DraftsPath,
    string? Error)
{
    /// <summary>
    /// Parses <c>draft --brief &lt;path&gt; [--drafts &lt;dir&gt;]</c>, <c>--help</c>
    /// and nothing else.
    /// </summary>
    public static DraftArguments Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (args.Count == 0)
        {
            return new DraftArguments(DraftInvocationKind.Help, null, null, "A command is required.");
        }

        if (args[0] is "--help" or "-h")
        {
            return new DraftArguments(DraftInvocationKind.Help, null, null, null);
        }

        if (args[0] != "draft")
        {
            return new DraftArguments(
                DraftInvocationKind.Help, null, null, $"Unknown command '{args[0]}'.");
        }

        string? briefPath = null;
        string? draftsPath = null;

        for (var index = 1; index < args.Count; index++)
        {
            var argument = args[index];
            if (argument is not ("--brief" or "--drafts"))
            {
                return new DraftArguments(
                    DraftInvocationKind.Help, null, null, $"Unknown argument '{argument}'.");
            }

            if (index + 1 >= args.Count || string.IsNullOrWhiteSpace(args[index + 1]))
            {
                return new DraftArguments(
                    DraftInvocationKind.Help, null, null, $"Option '{argument}' needs a value.");
            }

            var value = args[++index];
            if (argument == "--brief")
            {
                briefPath = value;
            }
            else
            {
                draftsPath = value;
            }
        }

        return briefPath is null
            ? new DraftArguments(DraftInvocationKind.Help, null, null, "Option '--brief' is required.")
            : new DraftArguments(DraftInvocationKind.Draft, briefPath, draftsPath, null);
    }
}
