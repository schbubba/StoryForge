using StoryForge.ShortDrama.Exports;

namespace StoryForge.App;

/// <summary>What the <c>export</c> command should do.</summary>
public enum ExportAction
{
    Help = 0,
    Episode,
    Season,
    Credits,
    Profile,
    Settings,
}

/// <summary>Parsed arguments for <c>export</c>.</summary>
public sealed record ExportCommandArguments
{
    public ExportAction Action { get; init; }

    public string? Error { get; init; }

    public string? ProjectId { get; init; }

    public string? EpisodeId { get; init; }

    public string? SeasonId { get; init; }

    public string? ProfileName { get; init; }

    public string? OutputPath { get; init; }

    public string? ProjectsPath { get; init; }

    public IReadOnlyList<ExportCredit> Credits { get; init; } = Array.Empty<ExportCredit>();

    public bool RollingCredits { get; init; }

    public ExportProfile? Profile { get; init; }

    /// <summary>Parses <c>export [episode|season|credits|profile|settings] ...</c>.</summary>
    public static ExportCommandArguments Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (args.Count == 0 || args[0] is "help" or "--help" or "-h")
        {
            return new ExportCommandArguments { Action = ExportAction.Help };
        }

        var action = args[0] switch
        {
            "episode" => ExportAction.Episode,
            "season" => ExportAction.Season,
            "credits" => ExportAction.Credits,
            "profile" => ExportAction.Profile,
            "settings" => ExportAction.Settings,
            _ => (ExportAction?)null,
        };
        if (action is null)
        {
            return Failure($"Unknown export action '{args[0]}'.");
        }

        var projectId = default(string);
        var episodeId = default(string);
        var seasonId = default(string);
        var profileName = default(string);
        var outputPath = default(string);
        var projectsPath = default(string);
        var credits = new List<ExportCredit>();
        var rolling = false;
        var profileFormat = ExportFormat.Markdown;
        string? platform = null;
        string? marker = null;
        var includeCredits = true;
        string? profileSlug = null;

        for (var index = 1; index < args.Count; index++)
        {
            var argument = args[index];
            var value = index + 1 < args.Count ? args[index + 1] : null;
            switch (argument)
            {
                case "--project":
                    projectId = RequireValue(argument, value);
                    index++;
                    break;
                case "--episode":
                    episodeId = RequireValue(argument, value);
                    index++;
                    break;
                case "--season":
                    seasonId = RequireValue(argument, value);
                    index++;
                    break;
                case "--profile":
                    profileName = RequireValue(argument, value);
                    index++;
                    break;
                case "--out":
                    outputPath = RequireValue(argument, value);
                    index++;
                    break;
                case "--projects":
                    projectsPath = RequireValue(argument, value);
                    index++;
                    break;
                case "--credit":
                    credits.Add(ParseCredit(RequireValue(argument, value)));
                    index++;
                    break;
                case "--rolling":
                    rolling = true;
                    break;
                case "--name":
                    profileSlug = RequireValue(argument, value);
                    index++;
                    break;
                case "--format":
                    profileFormat = RequireValue(argument, value).ToLowerInvariant() switch
                    {
                        "markdown" or "md" => ExportFormat.Markdown,
                        "fountain" => ExportFormat.Fountain,
                        _ => throw new ArgumentException(
                            "--format must be 'markdown' or 'fountain'."),
                    };
                    index++;
                    break;
                case "--platform":
                    platform = RequireValue(argument, value);
                    index++;
                    break;
                case "--marker":
                    marker = RequireValue(argument, value);
                    index++;
                    break;
                case "--no-credits":
                    includeCredits = false;
                    break;
                default:
                    return Failure($"Unknown export option '{argument}'.");
            }
        }

        if (string.IsNullOrWhiteSpace(projectId))
        {
            return Failure("--project is required.");
        }

        switch (action)
        {
            case ExportAction.Episode when string.IsNullOrWhiteSpace(episodeId):
                return Failure("--episode is required for 'export episode'.");
            case ExportAction.Episode when string.IsNullOrWhiteSpace(outputPath):
                return Failure("--out is required for 'export episode'.");
            case ExportAction.Season when string.IsNullOrWhiteSpace(seasonId):
                return Failure("--season is required for 'export season'.");
            case ExportAction.Season when string.IsNullOrWhiteSpace(outputPath):
                return Failure("--out is required for 'export season'.");
            case ExportAction.Credits when credits.Count == 0:
                return Failure("At least one --credit '<role>=<name>' is required.");
            case ExportAction.Profile when string.IsNullOrWhiteSpace(profileSlug):
                return Failure("--name is required for 'export profile'.");
        }

        if (action == ExportAction.Profile)
        {
            try
            {
                var profile = ExportProfile.Create(
                    profileSlug!,
                    profileFormat,
                    platform,
                    includeCredits,
                    marker);
                profile.Validate();
                return new ExportCommandArguments
                {
                    Action = ExportAction.Profile,
                    ProjectId = projectId,
                    ProjectsPath = projectsPath,
                    Profile = profile,
                };
            }
            catch (ArgumentException exception)
            {
                return Failure(exception.Message);
            }
        }

        return new ExportCommandArguments
        {
            Action = action.Value,
            ProjectId = projectId,
            EpisodeId = episodeId,
            SeasonId = seasonId,
            ProfileName = profileName,
            OutputPath = outputPath,
            ProjectsPath = projectsPath,
            Credits = credits,
            RollingCredits = rolling,
        };
    }

    private static ExportCredit ParseCredit(string value)
    {
        var separator = value.IndexOf('=', StringComparison.Ordinal);
        if (separator <= 0 || separator == value.Length - 1)
        {
            throw new ArgumentException(
                $"--credit value '{value}' must use the form '<role>=<name>'.");
        }

        return ExportCredit.Create(value[..separator], value[(separator + 1)..]);
    }

    private static string RequireValue(string argument, string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? throw new ArgumentException($"{argument} requires a value.")
            : value;

    private static ExportCommandArguments Failure(string message) =>
        new() { Action = ExportAction.Help, Error = message };
}
