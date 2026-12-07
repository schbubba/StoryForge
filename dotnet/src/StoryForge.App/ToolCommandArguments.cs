using System.Globalization;

namespace StoryForge.App;

/// <summary>Which tool action the process was asked to run.</summary>
public enum ToolAction
{
    Help = 0,
    List,
    Run,
}

/// <summary>Parsed command line for <c>StoryForge.App tool</c>.</summary>
public sealed record ToolCommandArguments(
    ToolAction Action,
    string? ProjectId = null,
    string? ArtifactId = null,
    int? Version = null,
    string? ToolId = null,
    string? ProjectsPath = null,
    string? Error = null)
{
    /// <summary>Default tool when <c>--tool</c> is omitted.</summary>
    public const string DefaultToolId = "character-extraction";

    public static ToolCommandArguments Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (args.Count < 2 || args[1] is "--help" or "-h")
        {
            return new ToolCommandArguments(ToolAction.Help);
        }

        if (args[1] == "list")
        {
            return args.Count == 2
                ? new ToolCommandArguments(ToolAction.List)
                : Invalid("'tool list' takes no options.");
        }

        if (args[1] != "run")
        {
            return Invalid($"Unknown tool command '{args[1]}'.");
        }

        string? project = null;
        string? artifact = null;
        int? version = null;
        string? toolId = null;
        string? projects = null;
        for (var index = 2; index < args.Count; index++)
        {
            var option = args[index];
            if (option is "--help" or "-h")
            {
                return new ToolCommandArguments(ToolAction.Help);
            }

            if (option is not ("--project" or "--artifact" or "--version"
                or "--tool" or "--projects"))
            {
                return Invalid($"Unknown option '{option}'.");
            }

            if (index + 1 >= args.Count)
            {
                return Invalid($"Option '{option}' needs a value.");
            }

            var value = args[++index];
            switch (option)
            {
                case "--project":
                    project = value;
                    break;
                case "--artifact":
                    artifact = value;
                    break;
                case "--version":
                    if (!int.TryParse(
                        value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
                        || parsed < 1)
                    {
                        return Invalid("--version must be a positive integer.");
                    }

                    version = parsed;
                    break;
                case "--tool":
                    toolId = value;
                    break;
                case "--projects":
                    projects = value;
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(project))
        {
            return Invalid("'tool run' needs --project.");
        }

        if (string.IsNullOrWhiteSpace(artifact))
        {
            return Invalid("'tool run' needs --artifact.");
        }

        if (version is null)
        {
            return Invalid("'tool run' needs --version.");
        }

        return new ToolCommandArguments(
            ToolAction.Run,
            project,
            artifact,
            version,
            toolId ?? DefaultToolId,
            projects);
    }

    private static ToolCommandArguments Invalid(string message) =>
        new(ToolAction.Help, Error: message);
}
