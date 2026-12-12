using System.Text.Json;
using System.Text.RegularExpressions;
using StoryForge.ShortDrama.Episodes;

namespace StoryForge.App;

/// <summary>One unusable brief field.</summary>
public sealed record BriefValidationError(string Field, string Message);

/// <summary>The result of validating a brief before any inference request is made.</summary>
public sealed record BriefValidationResult(
    EpisodeBrief? Brief,
    int PromptCharacters,
    IReadOnlyList<BriefValidationError> Errors)
{
    /// <summary>Whether the brief parsed and its planning prompt fits the builder's ceiling.</summary>
    public bool IsValid => Errors.Count == 0 && Brief is not null;
}

/// <summary>
/// Validates a brief file without contacting the inference service.
/// </summary>
/// <remarks>
/// JSON shape errors are collected per property so one run reports every bad
/// field, not just the first. The raw values are then handed to
/// <see cref="EpisodeBrief.Create"/> for the authoritative domain checks, and the
/// planning prompt that `draft` sends first is assembled to verify
/// <see cref="EpisodePromptBuilder.MaxPromptCharacters"/>.
/// </remarks>
public sealed class BriefValidator
{
    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly EpisodePromptBuilder _promptBuilder;

    public BriefValidator()
        : this(new EpisodePromptBuilder())
    {
    }

    public BriefValidator(EpisodePromptBuilder promptBuilder)
    {
        ArgumentNullException.ThrowIfNull(promptBuilder);
        _promptBuilder = promptBuilder;
    }

    public async Task<BriefValidationResult> ValidateFileAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var json = await BriefFile.ReadTextAsync(path, cancellationToken)
            .ConfigureAwait(false);
        return Validate(json);
    }

    public BriefValidationResult Validate(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Invalid("brief", "The brief file is empty.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, DocumentOptions);
        }
        catch (JsonException exception)
        {
            return Invalid("json", DescribeJsonError(exception));
        }

        using (document)
        {
            return Validate(document.RootElement);
        }
    }

    private BriefValidationResult Validate(JsonElement root)
    {
        var errors = new List<BriefValidationError>();
        if (root.ValueKind != JsonValueKind.Object)
        {
            errors.Add(new BriefValidationError("brief", "must be a JSON object."));
            return new BriefValidationResult(null, 0, errors);
        }

        var title = ReadText(
            root, "title", "Title", required: true, EpisodeBrief.TitleMaxLength, null, errors);
        var premise = ReadText(
            root, "premise", "Premise", required: true, EpisodeBrief.PremiseMaxLength, null, errors);
        var tone = ReadText(
            root, "tone", "Tone", required: false, EpisodeBrief.ToneMaxLength, null, errors);
        var targetMinutes = ReadInteger(root, "targetMinutes", 1, null, errors);
        var targetWords = ReadInteger(root, "targetWords", 1, null, errors);
        var constraints = ReadTextArray(
            root,
            "constraints",
            "Constraint",
            EpisodeBrief.MaxConstraints,
            EpisodeBrief.ConstraintMaxLength,
            normalizeWhitespace: false,
            errors);
        var cast = ReadCast(root, errors);
        var bannedTerms = ReadTextArray(
            root,
            "bannedTerms",
            "Banned term",
            EpisodeBrief.MaxBannedTerms,
            EpisodeBrief.TermMaxLength,
            normalizeWhitespace: true,
            errors);
        var requiredMentions = ReadTextArray(
            root,
            "requiredMentions",
            "Required mention",
            EpisodeBrief.MaxRequiredMentions,
            EpisodeBrief.TermMaxLength,
            normalizeWhitespace: true,
            errors);
        var maxScenes = ReadInteger(root, "maxScenes", 1, EpisodeBrief.MaxScenesLimit, errors);

        var overlap = requiredMentions.FirstOrDefault(
            term => bannedTerms.Contains(term, StringComparer.OrdinalIgnoreCase));
        if (overlap is not null)
        {
            errors.Add(new BriefValidationError(
                "requiredMentions", $"'{overlap}' cannot be both banned and required."));
        }

        if (errors.Count > 0)
        {
            return new BriefValidationResult(null, 0, errors);
        }

        EpisodeBrief brief;
        try
        {
            brief = EpisodeBrief.Create(
                title!,
                premise!,
                tone,
                targetMinutes is null && targetWords is null
                    ? null
                    : new EpisodeLength(targetMinutes, targetWords),
                constraints,
                cast,
                bannedTerms,
                requiredMentions,
                maxScenes);
        }
        catch (ArgumentException exception)
        {
            errors.Add(new BriefValidationError(FieldFor(exception.ParamName), Clean(exception.Message)));
            return new BriefValidationResult(null, 0, errors);
        }

        try
        {
            var messages = _promptBuilder.BuildPlan(brief);
            var characters = messages.Sum(message => message.Content?.Length ?? 0);
            return new BriefValidationResult(brief, characters, Array.Empty<BriefValidationError>());
        }
        catch (ArgumentException exception)
        {
            errors.Add(new BriefValidationError("prompt", Clean(exception.Message)));
            return new BriefValidationResult(brief, 0, errors);
        }
    }

    private static CastMember[] ReadCast(JsonElement root, List<BriefValidationError> errors)
    {
        if (!TryGetProperty(root, "cast", out var property) || property.ValueKind == JsonValueKind.Null)
        {
            return Array.Empty<CastMember>();
        }

        if (property.ValueKind != JsonValueKind.Array)
        {
            errors.Add(new BriefValidationError("cast", "must be an array of objects."));
            return Array.Empty<CastMember>();
        }

        if (property.GetArrayLength() > EpisodeBrief.MaxCastMembers)
        {
            errors.Add(new BriefValidationError(
                "cast", $"At most {EpisodeBrief.MaxCastMembers} cast members are accepted."));
        }

        var cast = new List<CastMember>();
        var index = 0;
        foreach (var item in property.EnumerateArray())
        {
            var field = $"cast[{index}]";
            if (item.ValueKind != JsonValueKind.Object)
            {
                errors.Add(new BriefValidationError(field, "must be an object."));
                index++;
                continue;
            }

            var before = errors.Count;
            var name = ReadText(
                item,
                "name",
                "Cast member name",
                required: true,
                CastMember.NameMaxLength,
                field,
                errors);
            var role = ReadText(
                item,
                "role",
                "Cast member role",
                required: false,
                CastMember.RoleMaxLength,
                field,
                errors);
            var description = ReadText(
                item,
                "description",
                "Cast member description",
                required: false,
                CastMember.DescriptionMaxLength,
                field,
                errors);

            if (errors.Count == before && name is not null)
            {
                cast.Add(CastMember.Create(name, role, description));
            }

            index++;
        }

        return cast.ToArray();
    }

    private static string? ReadText(
        JsonElement element,
        string name,
        string label,
        bool required,
        int maxLength,
        string? prefix,
        List<BriefValidationError> errors)
    {
        var field = prefix is null ? name : $"{prefix}.{name}";
        if (!TryGetProperty(element, name, out var property) || property.ValueKind == JsonValueKind.Null)
        {
            if (required)
            {
                errors.Add(new BriefValidationError(field, $"{label} is required."));
            }

            return null;
        }

        if (property.ValueKind != JsonValueKind.String)
        {
            errors.Add(new BriefValidationError(field, $"{label} must be a string."));
            return null;
        }

        var value = property.GetString()?.Trim();
        if (string.IsNullOrEmpty(value))
        {
            if (required)
            {
                errors.Add(new BriefValidationError(field, $"{label} is required."));
            }

            return null;
        }

        if (value.Length > maxLength)
        {
            errors.Add(new BriefValidationError(
                field, $"{label} must be at most {maxLength} characters; it is {value.Length}."));
            return null;
        }

        return value;
    }

    private static string[] ReadTextArray(
        JsonElement root,
        string name,
        string label,
        int maxCount,
        int maxLength,
        bool normalizeWhitespace,
        List<BriefValidationError> errors)
    {
        if (!TryGetProperty(root, name, out var property) || property.ValueKind == JsonValueKind.Null)
        {
            return Array.Empty<string>();
        }

        if (property.ValueKind != JsonValueKind.Array)
        {
            errors.Add(new BriefValidationError(name, "must be an array of strings."));
            return Array.Empty<string>();
        }

        if (property.GetArrayLength() > maxCount)
        {
            errors.Add(new BriefValidationError(
                name, $"At most {maxCount} {label.ToLowerInvariant()} entries are accepted."));
        }

        var values = new List<string>();
        var index = 0;
        foreach (var item in property.EnumerateArray())
        {
            var field = $"{name}[{index}]";
            if (item.ValueKind != JsonValueKind.String)
            {
                errors.Add(new BriefValidationError(field, "must be a string."));
                index++;
                continue;
            }

            var value = item.GetString()?.Trim();
            if (string.IsNullOrEmpty(value))
            {
                errors.Add(new BriefValidationError(field, "must not be empty."));
            }
            else if (value.Length > maxLength)
            {
                errors.Add(new BriefValidationError(
                    field, $"must be at most {maxLength} characters; it is {value.Length}."));
            }
            else
            {
                values.Add(normalizeWhitespace ? NormalizeWhitespace(value) : value);
            }

            index++;
        }

        return values.ToArray();
    }

    private static int? ReadInteger(
        JsonElement root,
        string name,
        int minimum,
        int? maximum,
        List<BriefValidationError> errors)
    {
        if (!TryGetProperty(root, name, out var property) || property.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        var description = maximum is int max
            ? $"between {minimum} and {max}"
            : "a positive integer";
        if (property.ValueKind != JsonValueKind.Number || !property.TryGetInt32(out var value))
        {
            errors.Add(new BriefValidationError(name, $"must be {description}."));
            return null;
        }

        if (value < minimum || (maximum is int upper && value > upper))
        {
            errors.Add(new BriefValidationError(name, $"must be {description}."));
            return null;
        }

        return value;
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static string NormalizeWhitespace(string value) =>
        Regex.Replace(value, "\\s+", " ");

    private static string FieldFor(string? parameter) => parameter switch
    {
        "title" => "title",
        "premise" => "premise",
        "tone" => "tone",
        "constraints" => "constraints",
        "cast" => "cast",
        "bannedTerms" => "bannedTerms",
        "requiredMentions" => "requiredMentions",
        "maxScenes" => "maxScenes",
        "targetMinutes" => "targetMinutes",
        "targetWords" => "targetWords",
        _ => "brief",
    };

    private static string DescribeJsonError(JsonException exception)
    {
        var line = exception.LineNumber is long lineNumber ? lineNumber + 1 : (long?)null;
        var position = exception.BytePositionInLine is long bytePosition ? bytePosition + 1 : (long?)null;
        var location = line is long l && position is long p
            ? $" (line {l}, position {p})"
            : string.Empty;

        return $"The brief is not valid JSON{location}: {Clean(exception.Message)}";
    }

    private static string Clean(string message)
    {
        var parameter = message.IndexOf("(Parameter", StringComparison.Ordinal);
        if (parameter >= 0)
        {
            message = message[..parameter];
        }

        return message.ReplaceLineEndings(" ").Trim();
    }

    private static BriefValidationResult Invalid(string field, string message) =>
        new(null, 0, new[] { new BriefValidationError(field, message) });
}
