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
    string? Error)
{
    /// <summary>
    /// Parses <c>draft --brief &lt;path&gt; [--provider &lt;id&gt;] [--model &lt;id&gt;] [--drafts &lt;dir&gt;]</c>,
    /// <c>doctor [--brief &lt;path&gt;] [--smoke] [--provider &lt;id&gt;] [--model &lt;id&gt;]</c>,
    /// <c>validate --brief &lt;path&gt;</c>,
    /// <c>compare [--drafts &lt;dir&gt;]</c>,
    /// <c>rate --id &lt;id&gt; --score &lt;1-5&gt; [--notes &lt;text&gt;] [--drafts &lt;dir&gt;]</c>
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
            return new CommandArguments(
                CommandKind.Help, null, null, null, null, null, false, null, null, null);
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
            providerId, modelId, null);
    }

    private static bool IsAllowed(CommandKind kind, string argument) => kind switch
    {
        CommandKind.Draft => argument is "--brief" or "--drafts" or "--provider" or "--model",
        CommandKind.Doctor => argument is "--brief" or "--smoke" or "--provider" or "--model",
        CommandKind.Validate => argument is "--brief",
        CommandKind.Compare => argument is "--drafts",
        CommandKind.Rate => argument is "--id" or "--score" or "--notes" or "--drafts",
        _ => false,
    };

    private static CommandArguments Help(string error) =>
        new(CommandKind.Help, null, null, null, null, null, false, null, null, error);
}
