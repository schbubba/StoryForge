using System.Globalization;
using InferencePlatform.Contracts.Models;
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

    Diff,

    Rate,

    Graph,

    ProjectCreate,

    ProjectOpen,

    ProjectList,

    ProjectImport,

    ProjectGraphBackfill,

    ProjectSeriesCreate,

    ProjectSeasonCreate,

    ProjectEpisodeCreate,

    ProjectTree,

    ProjectSeriesMove,

    ProjectSeasonMove,

    ProjectEpisodeMove,

    ProjectCharacterCreate,

    ProjectCharacterList,

    ProjectCharacterShow,

    ProjectCharacterUpdate,

    ProjectCharacterDelete,

    ProjectCharacterRelate,

    ProjectCharacterUnrelate,

    ProjectCharacterStateSet,

    ProjectCharacterStateClear,

    ProjectLocationCreate,

    ProjectLocationList,

    ProjectLocationShow,

    ProjectLocationUpdate,

    ProjectLocationDelete,

    ProjectLocationChange,

    ProjectCanonPropose,

    ProjectCanonList,

    ProjectCanonShow,

    ProjectCanonApprove,

    ProjectCanonReject,

    ProjectContext,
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
    string? ProjectId,
    string? EpisodeId,
    string? ProjectTitle,
    string? ProjectsPath,
    bool DryRun,
    string? Error,
    string? ProjectNodeId = null,
    string? SeriesId = null,
    string? SeasonId = null,
    string? BeforeId = null,
    string? AfterId = null,
    string? ArtifactId = null,
    int? ArtifactVersion = null,
    bool Trace = false,
    bool Inputs = false,
    string? CharacterName = null,
    string? CharacterAppearance = null,
    string? CharacterVoice = null,
    string? CharacterPersonality = null,
    string? CharacterBackground = null,
    IReadOnlyList<string>? Motivations = null,
    IReadOnlyList<string>? Knowledge = null,
    string? RelationshipTargetId = null,
    string? RelationshipKind = null,
    string? RelationshipDescription = null,
    int? SceneNumber = null,
    IReadOnlyList<string>? Clothing = null,
    IReadOnlyList<string>? Injuries = null,
    IReadOnlyList<string>? TemporaryKnowledge = null,
    string? LocationName = null,
    string? LocationDescription = null,
    string? LocationLayout = null,
    string? LocationAtmosphere = null,
    IReadOnlyList<string>? Props = null,
    IReadOnlyList<string>? Conditions = null,
    IReadOnlyList<string>? LocationCharacterIds = null,
    string? ChangeSummary = null,
    string? CanonStatement = null,
    string? CanonSubject = null,
    string? CanonSource = null,
    string? CanonSupersedesId = null,
    string? CanonDecisionNote = null,
    int? MaxCharacters = null,
    int? FromArtifactVersion = null,
    int? ToArtifactVersion = null,
    Locality? RequiredLocality = null,
    Locality? PreferredLocality = null,
    SelectionObjective? Objective = null)
{
    /// <summary>
    /// Parses the drafting commands, the artifact graph query, the project
    /// commands and <c>--help</c>. Anything else is a usage error.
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
                CommandKind.Help, null, null, null, null, null, false, null, null,
                null, null, null, null, false, null);
        }

        if (args[0] == "project")
        {
            return ParseProject(args);
        }

        var kind = args[0] switch
        {
            "draft" => CommandKind.Draft,
            "doctor" => CommandKind.Doctor,
            "validate" => CommandKind.Validate,
            "compare" => CommandKind.Compare,
            "diff" => CommandKind.Diff,
            "rate" => CommandKind.Rate,
            "graph" => CommandKind.Graph,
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
        string? projectId = null;
        string? episodeId = null;
        string? projectsPath = null;
        string? artifactId = null;
        int? artifactVersion = null;
        int? fromArtifactVersion = null;
        int? toArtifactVersion = null;
        var smoke = false;
        var trace = false;
        var inputs = false;
        Locality? requiredLocality = null;
        Locality? preferredLocality = null;
        SelectionObjective? objective = null;

        for (var index = 1; index < args.Count; index++)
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

            if (!IsAllowed(kind.Value, argument))
            {
                return Help($"Unknown argument '{argument}' for '{args[0]}'.");
            }

            if (argument == "--smoke")
            {
                smoke = true;
                continue;
            }

            if (argument == "--trace")
            {
                trace = true;
                continue;
            }

            if (argument == "--inputs")
            {
                inputs = true;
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
                case "--project":
                    projectId = value;
                    break;
                case "--episode":
                    episodeId = value;
                    break;
                case "--projects":
                    projectsPath = value;
                    break;
                case "--id":
                    recordId = value;
                    break;
                case "--artifact":
                    artifactId = value;
                    break;
                case "--from" when int.TryParse(
                    value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedFrom)
                    && parsedFrom >= 1:
                    fromArtifactVersion = parsedFrom;
                    break;
                case "--from":
                    return Help("Option '--from' must be a positive integer.");
                case "--to" when int.TryParse(
                    value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedTo)
                    && parsedTo >= 1:
                    toArtifactVersion = parsedTo;
                    break;
                case "--to":
                    return Help("Option '--to' must be a positive integer.");
                case "--version" when int.TryParse(
                    value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedVersion)
                    && parsedVersion >= 1:
                    artifactVersion = parsedVersion;
                    break;
                case "--version":
                    return Help("Option '--version' must be a positive integer.");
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

        if (kind.Value == CommandKind.Draft && briefPath is null)
        {
            return Help("Option '--brief' is required.");
        }

        if (kind.Value == CommandKind.Validate && briefPath is null)
        {
            if (projectId is null)
            {
                return Help("Option '--brief' or '--project' is required.");
            }

            if (episodeId is not null)
            {
                return Help("Option '--episode' requires '--brief'.");
            }
        }

        if (projectId is not null && draftsPath is not null)
        {
            return Help("Options '--project' and '--drafts' cannot be used together.");
        }

        if (episodeId is not null && projectId is null)
        {
            return Help("Option '--episode' requires '--project'.");
        }

        if (projectsPath is not null && projectId is null)
        {
            return Help("Option '--projects' requires '--project'.");
        }

        if (kind.Value == CommandKind.Graph)
        {
            if (projectId is null)
            {
                return Help("Option '--project' is required.");
            }

            if (trace && inputs)
            {
                return Help("Options '--trace' and '--inputs' cannot be used together.");
            }

            if (artifactId is null)
            {
                if (artifactVersion is not null)
                {
                    return Help("Option '--version' requires '--artifact'.");
                }

                if (trace)
                {
                    return Help("Option '--trace' requires '--artifact'.");
                }

                if (inputs)
                {
                    return Help("Option '--inputs' requires '--artifact'.");
                }
            }
        }

        if (kind.Value == CommandKind.Diff)
        {
            if (projectId is null)
            {
                return Help("Option '--project' is required.");
            }

            if (artifactId is null)
            {
                return Help("Option '--artifact' is required.");
            }

            if (fromArtifactVersion is null)
            {
                return Help("Option '--from' is required.");
            }

            if (toArtifactVersion is null)
            {
                return Help("Option '--to' is required.");
            }
        }

        if (kind.Value == CommandKind.Rate && recordId is null)
        {
            return Help("Option '--id' is required.");
        }

        if (kind.Value == CommandKind.Rate && score is null)
        {
            return Help("Option '--score' is required.");
        }

        if (LocalityArguments.Validate(requiredLocality, preferredLocality) is { } error)
        {
            return Help(error);
        }

        return new CommandArguments(
            kind.Value, briefPath, draftsPath, recordId, score, notes, smoke,
            providerId, modelId, projectId, episodeId, null, projectsPath, false, null,
            ArtifactId: artifactId,
            ArtifactVersion: artifactVersion,
            Trace: trace,
            Inputs: inputs,
            FromArtifactVersion: fromArtifactVersion,
            ToArtifactVersion: toArtifactVersion,
            RequiredLocality: requiredLocality,
            PreferredLocality: preferredLocality,
            Objective: objective);
    }

    private static CommandArguments ParseProject(IReadOnlyList<string> args)
    {
        if (args.Count < 2)
        {
            return Help(
                "A project subcommand is required: create, open, list, show, import, "
                + "graph, validate, character, location, canon, context, series, season, "
                + "episode or tree.");
        }

        if (args[1] is "series" or "season" or "episode" or "tree")
        {
            return ParseProjectHierarchy(args);
        }

        if (args[1] == "character")
        {
            return ParseProjectCharacter(args);
        }

        if (args[1] == "location")
        {
            return ParseProjectLocation(args);
        }

        if (args[1] == "canon")
        {
            return ParseProjectCanon(args);
        }

        if (args[1] == "context")
        {
            return ParseProjectContext(args);
        }

        if (args[1] == "graph")
        {
            return ParseProjectGraph(args);
        }

        var kind = args[1] switch
        {
            "create" => CommandKind.ProjectCreate,
            "open" or "show" => CommandKind.ProjectOpen,
            "list" => CommandKind.ProjectList,
            "import" => CommandKind.ProjectImport,
            _ => (CommandKind?)null,
        };

        if (kind is null)
        {
            return Help($"Unknown project subcommand '{args[1]}'.");
        }

        string? projectId = null;
        string? projectTitle = null;
        string? draftsPath = null;
        string? projectsPath = null;
        var dryRun = false;

        for (var index = 2; index < args.Count; index++)
        {
            var argument = args[index];
            if (!IsAllowedProject(kind.Value, argument))
            {
                return Help($"Unknown argument '{argument}' for 'project {args[1]}'.");
            }

            if (argument == "--dry-run")
            {
                dryRun = true;
                continue;
            }

            if (index + 1 >= args.Count || string.IsNullOrWhiteSpace(args[index + 1]))
            {
                return Help($"Option '{argument}' needs a value.");
            }

            var value = args[++index];
            switch (argument)
            {
                case "--id":
                    projectId = value;
                    break;
                case "--title":
                    projectTitle = value;
                    break;
                case "--drafts":
                    draftsPath = value;
                    break;
                case "--projects":
                    projectsPath = value;
                    break;
            }
        }

        if (kind.Value != CommandKind.ProjectList && projectId is null)
        {
            return Help("Option '--id' is required.");
        }

        if (kind.Value == CommandKind.ProjectCreate && projectTitle is null)
        {
            return Help("Option '--title' is required.");
        }

        if (kind.Value == CommandKind.ProjectImport)
        {
            if (draftsPath is null)
            {
                return Help("Option '--drafts' is required.");
            }

            if (!dryRun)
            {
                return Help(
                    "Option '--dry-run' is required; actual import is not implemented yet.");
            }
        }

        return new CommandArguments(
            kind.Value, null, draftsPath, null, null, null, false, null, null,
            projectId, null, projectTitle, projectsPath, dryRun, null);
    }

    private static CommandArguments ParseProjectCharacter(IReadOnlyList<string> args)
    {
        if (args.Count < 3)
        {
            return Help(
                "A 'project character' subcommand is required: create, list, show, "
                + "update or delete.");
        }

        if (args[2] == "state")
        {
            return ParseProjectCharacterState(args);
        }

        var kind = args[2] switch
        {
            "create" => CommandKind.ProjectCharacterCreate,
            "list" => CommandKind.ProjectCharacterList,
            "show" => CommandKind.ProjectCharacterShow,
            "update" => CommandKind.ProjectCharacterUpdate,
            "delete" => CommandKind.ProjectCharacterDelete,
            "relate" => CommandKind.ProjectCharacterRelate,
            "unrelate" => CommandKind.ProjectCharacterUnrelate,
            _ => (CommandKind?)null,
        };
        if (kind is null)
        {
            return Help($"Unknown 'project character' subcommand '{args[2]}'.");
        }

        string? projectId = null;
        string? characterId = null;
        string? name = null;
        string? appearance = null;
        string? voice = null;
        string? personality = null;
        string? background = null;
        string? projectsPath = null;
        string? targetId = null;
        string? relationshipKind = null;
        string? relationshipDescription = null;
        List<string>? motivations = null;
        List<string>? knowledge = null;
        string? episodeId = null;
        int? sceneNumber = null;

        for (var index = 3; index < args.Count; index++)
        {
            var argument = args[index];
            if (!IsAllowedCharacter(kind.Value, argument))
            {
                return Help(
                    $"Unknown argument '{argument}' for 'project character {args[2]}'.");
            }

            // An empty value is meaningful here: it clears a field or a list.
            if (index + 1 >= args.Count)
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
                case "--id":
                    characterId = value;
                    break;
                case "--name":
                    name = value;
                    break;
                case "--appearance":
                    appearance = value;
                    break;
                case "--voice":
                    voice = value;
                    break;
                case "--personality":
                    personality = value;
                    break;
                case "--background":
                    background = value;
                    break;
                case "--motivation":
                    (motivations ??= new()).Add(value);
                    break;
                case "--knowledge":
                    (knowledge ??= new()).Add(value);
                    break;
                case "--target":
                    targetId = value;
                    break;
                case "--kind":
                    relationshipKind = value;
                    break;
                case "--description":
                    relationshipDescription = value;
                    break;
                case "--episode":
                    episodeId = value;
                    break;
                case "--scene" when int.TryParse(
                    value,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var parsedScene)
                    && parsedScene >= 1:
                    sceneNumber = parsedScene;
                    break;
                case "--scene":
                    return Help("Option '--scene' must be a positive integer.");
            }
        }

        if (projectId is null)
        {
            return Help("Option '--project' is required.");
        }

        if (kind != CommandKind.ProjectCharacterList && characterId is null)
        {
            return Help("Option '--id' is required.");
        }

        if (kind == CommandKind.ProjectCharacterCreate && name is null)
        {
            return Help("Option '--name' is required.");
        }

        if (name is not null && string.IsNullOrWhiteSpace(name))
        {
            return Help("Option '--name' cannot be empty.");
        }

        if (kind == CommandKind.ProjectCharacterUpdate
            && name is null
            && appearance is null
            && voice is null
            && personality is null
            && background is null
            && motivations is null
            && knowledge is null)
        {
            return Help(
                "One of '--name', '--appearance', '--voice', '--personality', "
                + "'--background', '--motivation' or '--knowledge' is required.");
        }

        if (kind is CommandKind.ProjectCharacterRelate or CommandKind.ProjectCharacterUnrelate)
        {
            if (targetId is null)
            {
                return Help("Option '--target' is required.");
            }

            if (relationshipKind is null)
            {
                return Help("Option '--kind' is required.");
            }
        }

        if (sceneNumber is not null && episodeId is null)
        {
            return Help("Option '--scene' requires '--episode'.");
        }

        if (episodeId is not null && string.IsNullOrWhiteSpace(episodeId))
        {
            return Help("Option '--episode' cannot be empty.");
        }

        return new CommandArguments(
            kind.Value, null, null, null, null, null, false, null, null,
            projectId, episodeId, null, projectsPath, false, null,
            ProjectNodeId: characterId,
            CharacterName: name,
            CharacterAppearance: appearance,
            CharacterVoice: voice,
            CharacterPersonality: personality,
            CharacterBackground: background,
            Motivations: motivations,
            Knowledge: knowledge,
            RelationshipTargetId: targetId,
            RelationshipKind: relationshipKind,
            RelationshipDescription: relationshipDescription,
            SceneNumber: sceneNumber);
    }

    private static CommandArguments ParseProjectCharacterState(IReadOnlyList<string> args)
    {
        if (args.Count < 4)
        {
            return Help("A 'project character state' subcommand is required: set or clear.");
        }

        var kind = args[3] switch
        {
            "set" => CommandKind.ProjectCharacterStateSet,
            "clear" => CommandKind.ProjectCharacterStateClear,
            _ => (CommandKind?)null,
        };
        if (kind is null)
        {
            return Help($"Unknown 'project character state' subcommand '{args[3]}'.");
        }

        string? projectId = null;
        string? characterId = null;
        string? episodeId = null;
        string? projectsPath = null;
        int? sceneNumber = null;
        List<string>? clothing = null;
        List<string>? injuries = null;
        List<string>? knowledge = null;

        for (var index = 4; index < args.Count; index++)
        {
            var argument = args[index];
            if (!IsAllowedCharacterState(kind.Value, argument))
            {
                return Help(
                    $"Unknown argument '{argument}' for 'project character state {args[3]}'.");
            }

            if (index + 1 >= args.Count)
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
                case "--id":
                    characterId = value;
                    break;
                case "--episode":
                    episodeId = value;
                    break;
                case "--scene" when int.TryParse(
                    value,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var parsedScene)
                    && parsedScene >= 1:
                    sceneNumber = parsedScene;
                    break;
                case "--scene":
                    return Help("Option '--scene' must be a positive integer.");
                case "--clothing":
                    (clothing ??= new()).Add(value);
                    break;
                case "--injury":
                    (injuries ??= new()).Add(value);
                    break;
                case "--learned":
                    (knowledge ??= new()).Add(value);
                    break;
            }
        }

        if (projectId is null)
        {
            return Help("Option '--project' is required.");
        }

        if (characterId is null)
        {
            return Help("Option '--id' is required.");
        }

        if (episodeId is null)
        {
            return Help("Option '--episode' is required.");
        }

        if (string.IsNullOrWhiteSpace(episodeId))
        {
            return Help("Option '--episode' cannot be empty.");
        }

        return new CommandArguments(
            kind.Value, null, null, null, null, null, false, null, null,
            projectId, episodeId, null, projectsPath, false, null,
            ProjectNodeId: characterId,
            SceneNumber: sceneNumber,
            Clothing: clothing,
            Injuries: injuries,
            TemporaryKnowledge: knowledge);
    }

    private static CommandArguments ParseProjectLocation(IReadOnlyList<string> args)
    {
        if (args.Count < 3)
        {
            return Help(
                "A 'project location' subcommand is required: create, list, show, "
                + "update, delete or change.");
        }

        var kind = args[2] switch
        {
            "create" => CommandKind.ProjectLocationCreate,
            "list" => CommandKind.ProjectLocationList,
            "show" => CommandKind.ProjectLocationShow,
            "update" => CommandKind.ProjectLocationUpdate,
            "delete" => CommandKind.ProjectLocationDelete,
            "change" => CommandKind.ProjectLocationChange,
            _ => (CommandKind?)null,
        };
        if (kind is null)
        {
            return Help($"Unknown 'project location' subcommand '{args[2]}'.");
        }

        string? projectId = null;
        string? locationId = null;
        string? name = null;
        string? description = null;
        string? layout = null;
        string? atmosphere = null;
        string? projectsPath = null;
        string? summary = null;
        string? episodeId = null;
        List<string>? props = null;
        List<string>? conditions = null;
        List<string>? characterIds = null;

        for (var index = 3; index < args.Count; index++)
        {
            var argument = args[index];
            if (!IsAllowedLocation(kind.Value, argument))
            {
                return Help(
                    $"Unknown argument '{argument}' for 'project location {args[2]}'.");
            }

            // An empty value is meaningful here: it clears a field or a list.
            if (index + 1 >= args.Count)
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
                case "--id":
                    locationId = value;
                    break;
                case "--name":
                    name = value;
                    break;
                case "--description":
                    description = value;
                    break;
                case "--layout":
                    layout = value;
                    break;
                case "--atmosphere":
                    atmosphere = value;
                    break;
                case "--prop":
                    (props ??= new()).Add(value);
                    break;
                case "--condition":
                    (conditions ??= new()).Add(value);
                    break;
                case "--character":
                    (characterIds ??= new()).Add(value);
                    break;
                case "--summary":
                    summary = value;
                    break;
                case "--episode":
                    episodeId = value;
                    break;
            }
        }

        if (projectId is null)
        {
            return Help("Option '--project' is required.");
        }

        if (kind != CommandKind.ProjectLocationList && locationId is null)
        {
            return Help("Option '--id' is required.");
        }

        if (kind == CommandKind.ProjectLocationCreate && name is null)
        {
            return Help("Option '--name' is required.");
        }

        if (name is not null && string.IsNullOrWhiteSpace(name))
        {
            return Help("Option '--name' cannot be empty.");
        }

        if (kind == CommandKind.ProjectLocationUpdate
            && name is null
            && description is null
            && layout is null
            && atmosphere is null
            && props is null
            && conditions is null
            && characterIds is null)
        {
            return Help(
                "One of '--name', '--description', '--layout', '--atmosphere', "
                + "'--prop', '--condition' or '--character' is required.");
        }

        if (kind == CommandKind.ProjectLocationChange && summary is null)
        {
            return Help("Option '--summary' is required.");
        }

        if (summary is not null && string.IsNullOrWhiteSpace(summary))
        {
            return Help("Option '--summary' cannot be empty.");
        }

        return new CommandArguments(
            kind.Value, null, null, null, null, null, false, null, null,
            projectId, episodeId, null, projectsPath, false, null,
            ProjectNodeId: locationId,
            LocationName: name,
            LocationDescription: description,
            LocationLayout: layout,
            LocationAtmosphere: atmosphere,
            Props: props,
            Conditions: conditions,
            LocationCharacterIds: characterIds,
            ChangeSummary: summary);
    }

    private static CommandArguments ParseProjectCanon(IReadOnlyList<string> args)
    {
        if (args.Count < 3)
        {
            return Help(
                "A 'project canon' subcommand is required: propose, list, show, "
                + "approve or reject.");
        }

        var kind = args[2] switch
        {
            "propose" => CommandKind.ProjectCanonPropose,
            "list" => CommandKind.ProjectCanonList,
            "show" => CommandKind.ProjectCanonShow,
            "approve" => CommandKind.ProjectCanonApprove,
            "reject" => CommandKind.ProjectCanonReject,
            _ => (CommandKind?)null,
        };
        if (kind is null)
        {
            return Help($"Unknown 'project canon' subcommand '{args[2]}'.");
        }

        string? projectId = null;
        string? factId = null;
        string? statement = null;
        string? subject = null;
        string? source = null;
        string? supersedesId = null;
        string? note = null;
        string? projectsPath = null;

        for (var index = 3; index < args.Count; index++)
        {
            var argument = args[index];
            if (!IsAllowedCanon(kind.Value, argument))
            {
                return Help(
                    $"Unknown argument '{argument}' for 'project canon {args[2]}'.");
            }

            if (index + 1 >= args.Count)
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
                case "--id":
                    factId = value;
                    break;
                case "--statement":
                    statement = value;
                    break;
                case "--subject":
                    subject = value;
                    break;
                case "--source":
                    source = value;
                    break;
                case "--supersedes":
                    supersedesId = value;
                    break;
                case "--note":
                    note = value;
                    break;
            }
        }

        if (projectId is null)
        {
            return Help("Option '--project' is required.");
        }

        if (kind != CommandKind.ProjectCanonList && factId is null)
        {
            return Help("Option '--id' is required.");
        }

        if (kind == CommandKind.ProjectCanonPropose)
        {
            if (statement is null)
            {
                return Help("Option '--statement' is required.");
            }

            if (subject is null)
            {
                return Help("Option '--subject' is required.");
            }

            if (source is null)
            {
                return Help("Option '--source' is required.");
            }
        }

        return new CommandArguments(
            kind.Value, null, null, null, null, null, false, null, null,
            projectId, null, null, projectsPath, false, null,
            ProjectNodeId: factId,
            CanonStatement: statement,
            CanonSubject: subject,
            CanonSource: source,
            CanonSupersedesId: supersedesId,
            CanonDecisionNote: note);
    }

    private static CommandArguments ParseProjectContext(IReadOnlyList<string> args)
    {
        string? projectId = null;
        string? episodeId = null;
        string? briefPath = null;
        string? projectsPath = null;
        int? maxCharacters = null;

        for (var index = 2; index < args.Count; index++)
        {
            var argument = args[index];
            if (!IsAllowedContext(argument))
            {
                return Help($"Unknown argument '{argument}' for 'project context'.");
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
                case "--episode":
                    episodeId = value;
                    break;
                case "--brief":
                    briefPath = value;
                    break;
                case "--projects":
                    projectsPath = value;
                    break;
                case "--max-characters" when int.TryParse(
                    value,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var parsedMax)
                    && parsedMax >= 1:
                    maxCharacters = parsedMax;
                    break;
                case "--max-characters":
                    return Help("Option '--max-characters' must be a positive integer.");
            }
        }

        if (projectId is null)
        {
            return Help("Option '--project' is required.");
        }

        if (episodeId is null)
        {
            return Help("Option '--episode' is required.");
        }

        if (briefPath is null)
        {
            return Help("Option '--brief' is required.");
        }

        return new CommandArguments(
            CommandKind.ProjectContext, briefPath, null, null, null, null, false,
            null, null, projectId, episodeId, null, projectsPath, false, null,
            MaxCharacters: maxCharacters);
    }

    private static CommandArguments ParseProjectGraph(IReadOnlyList<string> args)
    {
        if (args.Count < 3 || args[2] != "backfill")
        {
            return Help("A 'project graph' subcommand is required: backfill.");
        }

        string? projectId = null;
        string? projectsPath = null;
        var dryRun = false;

        for (var index = 3; index < args.Count; index++)
        {
            var argument = args[index];
            if (argument == "--dry-run")
            {
                dryRun = true;
                continue;
            }

            if (argument is not "--project" and not "--projects")
            {
                return Help($"Unknown argument '{argument}' for 'project graph backfill'.");
            }

            if (index + 1 >= args.Count || string.IsNullOrWhiteSpace(args[index + 1]))
            {
                return Help($"Option '{argument}' needs a value.");
            }

            var value = args[++index];
            if (argument == "--project")
            {
                projectId = value;
            }
            else
            {
                projectsPath = value;
            }
        }

        if (projectId is null)
        {
            return Help("Option '--project' is required.");
        }

        return new CommandArguments(
            CommandKind.ProjectGraphBackfill, null, null, null, null, null, false, null,
            null, projectId, null, null, projectsPath, dryRun, null);
    }

    private static CommandArguments ParseProjectHierarchy(IReadOnlyList<string> args)
    {
        var noun = args[1];
        CommandKind? kind;
        var start = 2;

        if (noun == "tree")
        {
            kind = CommandKind.ProjectTree;
        }
        else
        {
            if (args.Count < 3)
            {
                return Help($"A subcommand is required after 'project {noun}': create or move.");
            }

            kind = (noun, args[2]) switch
            {
                ("series", "create") => CommandKind.ProjectSeriesCreate,
                ("series", "move") => CommandKind.ProjectSeriesMove,
                ("season", "create") => CommandKind.ProjectSeasonCreate,
                ("season", "move") => CommandKind.ProjectSeasonMove,
                ("episode", "create") => CommandKind.ProjectEpisodeCreate,
                ("episode", "move") => CommandKind.ProjectEpisodeMove,
                _ => null,
            };
            if (kind is null)
            {
                return Help($"Unknown 'project {noun}' subcommand '{args[2]}'.");
            }

            start = 3;
        }

        string? projectId = null;
        string? nodeId = null;
        string? title = null;
        string? seriesId = null;
        string? seasonId = null;
        string? beforeId = null;
        string? afterId = null;
        string? projectsPath = null;

        for (var index = start; index < args.Count; index++)
        {
            var argument = args[index];
            if (!IsAllowedProject(kind.Value, argument))
            {
                return Help($"Unknown argument '{argument}' for 'project {noun}'.");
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
                case "--id":
                    nodeId = value;
                    break;
                case "--title":
                    title = value;
                    break;
                case "--series":
                    seriesId = value;
                    break;
                case "--season":
                    seasonId = value;
                    break;
                case "--before":
                    beforeId = value;
                    break;
                case "--after":
                    afterId = value;
                    break;
            }
        }

        if (projectId is null)
        {
            return Help("Option '--project' is required.");
        }

        if (kind == CommandKind.ProjectTree)
        {
            return new CommandArguments(
                kind.Value, null, null, null, null, null, false, null, null,
                projectId, null, null, projectsPath, false, null);
        }

        if (nodeId is null)
        {
            return Help("Option '--id' is required.");
        }

        if (kind is CommandKind.ProjectSeriesCreate
            or CommandKind.ProjectSeasonCreate
            or CommandKind.ProjectEpisodeCreate)
        {
            if (title is null)
            {
                return Help("Option '--title' is required.");
            }

            if (kind == CommandKind.ProjectSeasonCreate && seriesId is null)
            {
                return Help("Option '--series' is required for 'project season create'.");
            }

            if (kind == CommandKind.ProjectEpisodeCreate
                && seasonId is not null
                && seriesId is null)
            {
                return Help("Option '--season' requires '--series' for 'project episode create'.");
            }
        }
        else
        {
            if (beforeId is not null && afterId is not null)
            {
                return Help("Options '--before' and '--after' cannot be used together.");
            }

            if (beforeId is null && afterId is null)
            {
                return Help("One of '--before' or '--after' is required for a move.");
            }

            if (kind == CommandKind.ProjectSeasonMove && seriesId is null)
            {
                return Help("Option '--series' is required for 'project season move'.");
            }
        }

        return new CommandArguments(
            kind.Value, null, null, null, null, null, false, null, null,
            projectId, null, title, projectsPath, false, null,
            ProjectNodeId: nodeId,
            SeriesId: seriesId,
            SeasonId: seasonId,
            BeforeId: beforeId,
            AfterId: afterId);
    }

    private static bool IsAllowed(CommandKind kind, string argument) => kind switch
    {
        CommandKind.Draft => argument is "--brief" or "--drafts" or "--provider"
            or "--model" or "--project" or "--episode" or "--projects",
        CommandKind.Doctor => argument is "--brief" or "--smoke" or "--provider" or "--model",
        CommandKind.Validate => argument is "--brief" or "--project" or "--episode"
            or "--projects",
        CommandKind.Compare => argument is "--drafts",
        CommandKind.Diff => argument is "--project" or "--projects" or "--artifact"
            or "--from" or "--to",
        CommandKind.Rate => argument is "--id" or "--score" or "--notes" or "--drafts",
        CommandKind.Graph => argument is "--project" or "--projects" or "--artifact"
            or "--version" or "--trace" or "--inputs",
        _ => false,
    };

    private static bool IsAllowedProject(CommandKind kind, string argument) => kind switch
    {
        CommandKind.ProjectCreate => argument is "--id" or "--title" or "--projects",
        CommandKind.ProjectOpen => argument is "--id" or "--projects",
        CommandKind.ProjectList => argument is "--projects",
        CommandKind.ProjectImport => argument is "--id" or "--drafts" or "--dry-run" or "--projects",
        CommandKind.ProjectGraphBackfill => argument is "--project" or "--projects"
            or "--dry-run",
        CommandKind.ProjectSeriesCreate => argument is "--project" or "--projects"
            or "--id" or "--title",
        CommandKind.ProjectSeasonCreate => argument is "--project" or "--projects"
            or "--id" or "--title" or "--series",
        CommandKind.ProjectEpisodeCreate => argument is "--project" or "--projects"
            or "--id" or "--title" or "--series" or "--season",
        CommandKind.ProjectTree => argument is "--project" or "--projects",
        CommandKind.ProjectSeriesMove => argument is "--project" or "--projects"
            or "--id" or "--before" or "--after",
        CommandKind.ProjectSeasonMove => argument is "--project" or "--projects"
            or "--id" or "--series" or "--before" or "--after",
        CommandKind.ProjectEpisodeMove => argument is "--project" or "--projects"
            or "--id" or "--before" or "--after",
        _ => false,
    };

    private static readonly string[] CharacterDetailOptions =
    {
        "--name",
        "--appearance",
        "--voice",
        "--personality",
        "--background",
        "--motivation",
        "--knowledge",
    };

    private static bool IsAllowedCharacter(CommandKind kind, string argument) => kind switch
    {
        CommandKind.ProjectCharacterCreate or CommandKind.ProjectCharacterUpdate =>
            argument is "--project" or "--projects" or "--id"
            || CharacterDetailOptions.Contains(argument),
        CommandKind.ProjectCharacterList => argument is "--project" or "--projects",
        CommandKind.ProjectCharacterShow => argument is "--project" or "--projects" or "--id"
            or "--episode" or "--scene",
        CommandKind.ProjectCharacterDelete => argument is
            "--project" or "--projects" or "--id",
        CommandKind.ProjectCharacterRelate => argument is "--project" or "--projects"
            or "--id" or "--target" or "--kind" or "--description",
        CommandKind.ProjectCharacterUnrelate => argument is "--project" or "--projects"
            or "--id" or "--target" or "--kind",
        _ => false,
    };

    private static readonly string[] LocationDetailOptions =
    {
        "--name",
        "--description",
        "--layout",
        "--atmosphere",
        "--prop",
        "--condition",
        "--character",
    };

    private static bool IsAllowedLocation(CommandKind kind, string argument) => kind switch
    {
        CommandKind.ProjectLocationCreate or CommandKind.ProjectLocationUpdate =>
            argument is "--project" or "--projects" or "--id"
            || LocationDetailOptions.Contains(argument),
        CommandKind.ProjectLocationList => argument is "--project" or "--projects",
        CommandKind.ProjectLocationShow or CommandKind.ProjectLocationDelete => argument is
            "--project" or "--projects" or "--id",
        CommandKind.ProjectLocationChange => argument is "--project" or "--projects"
            or "--id" or "--summary" or "--episode",
        _ => false,
    };

    private static bool IsAllowedContext(string argument) =>
        argument is "--project" or "--projects" or "--episode" or "--brief"
            or "--max-characters";

    private static bool IsAllowedCanon(CommandKind kind, string argument) => kind switch
    {
        CommandKind.ProjectCanonPropose => argument is "--project" or "--projects"
            or "--id" or "--statement" or "--subject" or "--source" or "--supersedes",
        CommandKind.ProjectCanonList => argument is "--project" or "--projects",
        CommandKind.ProjectCanonShow => argument is "--project" or "--projects" or "--id",
        CommandKind.ProjectCanonApprove or CommandKind.ProjectCanonReject =>
            argument is "--project" or "--projects" or "--id" or "--note",
        _ => false,
    };

    private static bool IsAllowedCharacterState(CommandKind kind, string argument) => kind switch
    {
        CommandKind.ProjectCharacterStateSet => argument is "--project" or "--projects"
            or "--id" or "--episode" or "--scene" or "--clothing" or "--injury"
            or "--learned",
        CommandKind.ProjectCharacterStateClear => argument is "--project" or "--projects"
            or "--id" or "--episode" or "--scene",
        _ => false,
    };

    private static CommandArguments Help(string error) =>
        new(CommandKind.Help, null, null, null, null, null, false, null, null,
            null, null, null, null, false, error);
}
