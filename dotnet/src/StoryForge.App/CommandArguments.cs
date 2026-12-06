namespace StoryForge.App;

/// <summary>Which command the process was asked to run.</summary>
public enum CommandKind
{
    /// <summary>Print usage; <see cref="CommandArguments.Error"/> explains why when set.</summary>
    Help = 0,

    Draft,

    Doctor,

    Compare,
}

/// <summary>Parsed command line for the console host.</summary>
public sealed record CommandArguments(
    CommandKind Kind,
    string? BriefPath,
    string? DraftsPath,
    string? Error)
{
    /// <summary>
    /// Parses <c>draft --brief &lt;path&gt; [--drafts &lt;dir&gt;]</c>,
    /// <c>doctor [--brief &lt;path&gt;]</c>, <c>compare [--drafts &lt;dir&gt;]</c>
    /// and <c>--help</c>. Anything else is a usage error.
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
            return new CommandArguments(CommandKind.Help, null, null, null);
        }

        var kind = args[0] switch
        {
            "draft" => CommandKind.Draft,
            "doctor" => CommandKind.Doctor,
            "compare" => CommandKind.Compare,
            _ => (CommandKind?)null,
        };

        if (kind is null)
        {
            return Help($"Unknown command '{args[0]}'.");
        }

        string? briefPath = null;
        string? draftsPath = null;

        for (var index = 1; index < args.Count; index++)
        {
            var argument = args[index];
            if (!IsAllowed(kind.Value, argument))
            {
                return Help($"Unknown argument '{argument}' for '{args[0]}'.");
            }

            if (index + 1 >= args.Count || string.IsNullOrWhiteSpace(args[index + 1]))
            {
                return Help($"Option '{argument}' needs a value.");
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

        return kind.Value == CommandKind.Draft && briefPath is null
            ? Help("Option '--brief' is required.")
            : new CommandArguments(kind.Value, briefPath, draftsPath, null);
    }

    private static bool IsAllowed(CommandKind kind, string argument) => kind switch
    {
        CommandKind.Draft => argument is "--brief" or "--drafts",
        CommandKind.Doctor => argument is "--brief",
        CommandKind.Compare => argument is "--drafts",
        _ => false,
    };

    private static CommandArguments Help(string error) =>
        new(CommandKind.Help, null, null, error);
}
