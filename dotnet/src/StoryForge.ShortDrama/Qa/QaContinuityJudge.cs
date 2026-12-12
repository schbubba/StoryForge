using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using InferencePlatform.Contracts;
using InferencePlatform.Contracts.Models;
using StoryForge.Core.Common;
using StoryForge.ShortDrama.Episodes;

namespace StoryForge.ShortDrama.Qa;

/// <summary>Reviews an artifact for continuity conflicts against approved canon.</summary>
public interface IQaContinuityJudge
{
    Task<QaContinuityJudgment> ReviewAsync(
        QaContinuityContext context,
        string text,
        InferenceTarget? target = null,
        CancellationToken cancellationToken = default);
}

/// <summary>One continuity judgment with its model provenance.</summary>
public sealed record QaContinuityJudgment
{
    public required string ProviderId { get; init; }

    public required string ModelId { get; init; }

    public required string RequestId { get; init; }

    public required string PromptVersion { get; init; }

    public required string PromptHash { get; init; }

    public required DateTimeOffset JudgedAt { get; init; }

    public required string Summary { get; init; }

    public required IReadOnlyList<QaContinuityFinding> Findings { get; init; }

    public TokenUsage? Usage { get; init; }
}

/// <summary>
/// Runs a continuity-only prompt through one non-streaming request. The judge
/// can report findings and cite approved facts; it cannot create, approve,
/// reject or rewrite canon.
/// </summary>
public sealed class QaContinuityJudge : IQaContinuityJudge
{
    private readonly IInferenceServiceClient _client;
    private readonly TimeProvider _clock;

    public QaContinuityJudge(IInferenceServiceClient client, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(clock);
        _client = client;
        _clock = clock;
    }

    public async Task<QaContinuityJudgment> ReviewAsync(
        QaContinuityContext context,
        string text,
        InferenceTarget? target = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(text);

        var messages = QaContinuityPromptBuilder.Build(context, text);
        var request = new InferenceRequest
        {
            Messages = messages,
            Model = target?.ModelId,
            Provider = target?.ProviderId,
            Selection = target?.SelectionCriteria,
            Parameters = new GenerationParameters
            {
                MaxTokens = QaContinuityPromptBuilder.MaxTokens,
                Temperature = 0,
            },
        };

        var result = await _client.InferAsync(request, cancellationToken)
            .ConfigureAwait(false);
        if (result.FinishReason is not (FinishReason.Stop or FinishReason.Unknown))
        {
            throw new InvalidDataException(
                result.FinishReason == FinishReason.Length
                    ? "The continuity judge stopped at the token limit; increase the output budget."
                    : $"The continuity judge ended with finish reason {result.FinishReason}.");
        }

        var payload = result.Output.Structured is JsonElement structured
            ? structured.ValueKind == JsonValueKind.String
                ? structured.GetString()
                : structured.GetRawText()
            : result.Output.Text;
        var judged = QaContinuityResponseParser.Parse(
            payload ?? string.Empty, context, text);

        return new QaContinuityJudgment
        {
            ProviderId = result.ProviderId,
            ModelId = result.ModelId,
            RequestId = result.RequestId,
            PromptVersion = QaContinuityPromptBuilder.Version,
            PromptHash = EpisodePromptBuilder.ComputeHash(messages),
            JudgedAt = _clock.GetUtcNow(),
            Summary = judged.Summary,
            Findings = judged.Findings,
            Usage = result.Usage,
        };
    }
}

/// <summary>The continuity prompt and its stable version.</summary>
public static class QaContinuityPromptBuilder
{
    public const string Version = "qa-continuity-v2";

    public const int MaxTokens = 1800;

    /// <summary>
    /// Builds the continuity conversation for one artifact. Every stored value
    /// that shares a line with a label is flattened through
    /// <see cref="PromptText.Inline"/>, so an imported brief or bible entry cannot
    /// forge a line the template never produced. Ids stay raw: they are validated
    /// slugs and cannot contain a line break. The artifact body is prose and is
    /// appended unchanged.
    /// </summary>
    public static IReadOnlyList<ChatMessage> Build(
        QaContinuityContext context,
        string text)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(text);

        var instructions =
            "You are a strict continuity reviewer for one story artifact.\n"
            + "Only APPROVED canon is authoritative. Proposed or rejected canon is not.\n"
            + "Report only conflicts supported by a direct quote from the artifact.\n"
            + "Classify a direct conflict with approved canon or a planned reference as hard;\n"
            + "classify uncertainty, missing knowledge or an unestablished detail as possible.\n"
            + "Never rewrite the artifact, never propose canon, and never mark canon approved.\n"
            + "Return only one JSON object with no markdown fences or commentary:\n"
            + "{\"summary\":\"...\",\"findings\":[{\"severity\":\"hard|possible\","
            + "\"code\":\"canon_contradiction\",\"message\":\"...\","
            + "\"factId\":\"approved-id or null\",\"evidence\":\"exact quote\"}]}\n"
            + "The code must use only lowercase letters, digits and underscores; never spaces, "
            + "hyphens or uppercase.\n"
            + "A hard canon contradiction must name the approved fact id in factId. factId must\n"
            + "be exactly one of the bracketed ids under APPROVED CANON, never a character or\n"
            + "location id; use null when the finding is not a hard canon contradiction.\n"
            + "Do not add keys. Use an empty findings array when nothing conflicts.";

        var user = new StringBuilder()
            .Append("BRIEF\nTitle: ").Append(PromptText.Inline(context.Brief.Title))
            .Append('\n')
            .Append("Premise: ").Append(PromptText.Inline(context.Brief.Premise))
            .Append('\n');
        if (context.Brief.Constraints.Count > 0)
        {
            user.Append("Constraints: ")
                .AppendJoin("; ", context.Brief.Constraints.Select(PromptText.Inline))
                .Append('\n');
        }

        user.Append("\nAPPROVED CANON\n");
        var approved = context.Bible.CanonFacts
            .Where(fact => fact.IsApproved
                && context.Bible.FindSuperseding(fact.Id) is null)
            .ToArray();
        if (approved.Length == 0)
        {
            user.Append("(none)\n");
        }
        else
        {
            foreach (var fact in approved)
            {
                user.Append("- [").Append(fact.Id).Append("] ")
                    .Append(PromptText.Inline(fact.Subject)).Append(": ")
                    .Append(PromptText.Inline(fact.Statement)).Append('\n');
            }
        }

        user.Append("\nCHARACTERS\n");
        if (context.Bible.Characters.Count == 0)
        {
            user.Append("(none)\n");
        }
        else
        {
            foreach (var character in context.Bible.Characters)
            {
                user.Append("- ").Append(character.Id).Append(": ")
                    .Append(PromptText.Inline(character.Name));
                if (character.Knowledge.Count > 0)
                {
                    user.Append("; knows: ")
                        .AppendJoin(", ", character.Knowledge.Select(PromptText.Inline));
                }

                if (context.EpisodeId is string episodeId)
                {
                    var state = character.ResolveState(episodeId, context.SceneNumber);
                    if (state is not null && state.State.TemporaryKnowledge.Count > 0)
                    {
                        user.Append("; temporary knowledge: ")
                            .AppendJoin(
                                ", ",
                                state.State.TemporaryKnowledge.Select(PromptText.Inline));
                    }
                }

                user.Append('\n');
            }
        }

        user.Append("\nLOCATIONS AND PROPS\n");
        if (context.Bible.Locations.Count == 0)
        {
            user.Append("(none)\n");
        }
        else
        {
            foreach (var location in context.Bible.Locations)
            {
                user.Append("- ").Append(location.Id).Append(": ")
                    .Append(PromptText.Inline(location.Name));
                if (location.Props.Count > 0)
                {
                    user.Append("; props: ")
                        .AppendJoin(", ", location.Props.Select(PromptText.Inline));
                }

                user.Append('\n');
            }
        }

        user.Append("\nPLANNED SCENE\n")
            .Append("scene id: ").Append(context.SceneId ?? "(episode)").Append('\n');
        if (context.LocationId is string locationId)
        {
            user.Append("location: ").Append(locationId).Append('\n');
        }

        if (context.SceneCharacterIds is { Count: > 0 } characters)
        {
            user.Append("characters: ").AppendJoin(", ", characters).Append('\n');
        }

        if (context.SceneProps is { Count: > 0 } props)
        {
            user.Append("props: ")
                .AppendJoin(", ", props.Select(PromptText.Inline)).Append('\n');
        }

        user.Append("\nARTIFACT\n").Append(text);

        return new[]
        {
            new ChatMessage { Role = MessageRole.System, Content = instructions },
            new ChatMessage { Role = MessageRole.User, Content = user.ToString() },
        };
    }

}

/// <summary>The validated content of one continuity judge response.</summary>
public sealed record QaContinuityJudgeResponse(
    string Summary,
    IReadOnlyList<QaContinuityFinding> Findings);

/// <summary>Strictly parses and validates the continuity judge's JSON.</summary>
public static class QaContinuityResponseParser
{
    private static readonly Regex CodePattern = new(
        "^[a-z][a-z0-9_]{2,64}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static QaContinuityJudgeResponse Parse(
        string payload,
        QaContinuityContext context,
        string artifactText)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(artifactText);
        if (string.IsNullOrWhiteSpace(payload))
        {
            throw new InvalidDataException("The continuity judge returned no JSON.");
        }

        var json = StripFence(payload.Trim());
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"The continuity judge returned invalid JSON: {exception.Message}", exception);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("The continuity judge response must be a JSON object.");
            }

            var allowedKeys = new HashSet<string>(StringComparer.Ordinal)
            {
                "summary", "findings",
            };
            foreach (var property in root.EnumerateObject())
            {
                if (!allowedKeys.Contains(property.Name))
                {
                    throw new InvalidDataException(
                        $"The continuity judge returned unknown key '{property.Name}'.");
                }
            }

            var summary = RequiredString(root, "summary", 1_000);
            if (!TryGetProperty(root, "findings", out var findingsElement)
                || findingsElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException(
                    "The continuity judge response must contain a 'findings' array.");
            }

            var approvedIds = context.Bible.CanonFacts
                .Where(fact => fact.IsApproved
                    && context.Bible.FindSuperseding(fact.Id) is null)
                .Select(fact => fact.Id)
                .ToHashSet(StringComparer.Ordinal);
            var findings = new List<QaContinuityFinding>();
            foreach (var element in findingsElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidDataException("Each continuity finding must be an object.");
                }

                RejectUnknownKeys(
                    element, "severity", "code", "message", "factId", "evidence");
                var severityText = RequiredString(element, "severity", 20);
                var severity = severityText switch
                {
                    "hard" => QaContinuitySeverity.Hard,
                    "possible" => QaContinuitySeverity.Possible,
                    _ => throw new InvalidDataException(
                        "Finding severity must be 'hard' or 'possible'."),
                };
                var code = RequiredString(element, "code", 65);
                if (!CodePattern.IsMatch(code))
                {
                    throw new InvalidDataException(
                        $"Continuity finding code '{code}' is not a lowercase slug.");
                }

                var message = RequiredString(element, "message", 500);
                var evidence = RequiredString(element, "evidence", 500);
                if (!artifactText.Contains(evidence, StringComparison.Ordinal))
                {
                    throw new InvalidDataException(
                        "Continuity evidence must be an exact quote from the artifact.");
                }

                var factId = OptionalString(element, "factId");
                if (factId is not null && !approvedIds.Contains(factId))
                {
                    throw new InvalidDataException(
                        $"Continuity finding cites '{factId}', which is not approved canon.");
                }

                if (severity == QaContinuitySeverity.Hard
                    && string.Equals(code, "canon_contradiction", StringComparison.Ordinal)
                    && factId is null)
                {
                    throw new InvalidDataException(
                        "A hard canon contradiction must cite an approved fact id.");
                }

                findings.Add(new QaContinuityFinding(
                    code, severity, message, factId, context.SceneId, evidence));
            }

            return new QaContinuityJudgeResponse(summary, findings);
        }
    }

    private static void RejectUnknownKeys(JsonElement element, params string[] allowed)
    {
        var keys = allowed.ToHashSet(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!keys.Contains(property.Name))
            {
                throw new InvalidDataException(
                    $"Continuity finding has unknown key '{property.Name}'.");
            }
        }
    }

    private static bool TryGetProperty(
        JsonElement element,
        string name,
        out JsonElement value) =>
        element.TryGetProperty(name, out value)
        || element.TryGetProperty(
            char.ToUpperInvariant(name[0]) + name[1..], out value);

    private static string RequiredString(JsonElement element, string name, int maxLength)
    {
        if (!TryGetProperty(element, name, out var value)
            || value.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException(
                $"The continuity judge response needs string '{name}'.");
        }

        var text = value.GetString()?.Trim() ?? string.Empty;
        if (text.Length == 0 || text.Length > maxLength)
        {
            throw new InvalidDataException(
                $"Continuity field '{name}' must be 1-{maxLength} characters.");
        }

        return text;
    }

    private static string? OptionalString(JsonElement element, string name)
    {
        if (!TryGetProperty(element, name, out var value)
            || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException(
                $"Continuity field '{name}' must be a string or null.");
        }

        var text = value.GetString()?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private static string StripFence(string payload)
    {
        if (payload is not ['`', '`', '`', ..])
        {
            return payload;
        }

        var firstLine = payload.IndexOf('\n');
        var lastFence = payload.LastIndexOf("```", StringComparison.Ordinal);
        if (firstLine < 0 || lastFence <= firstLine)
        {
            throw new InvalidDataException("The continuity judge returned an incomplete fence.");
        }

        var candidate = payload[(firstLine + 1)..lastFence].Trim();
        if (candidate.Length == 0)
        {
            throw new InvalidDataException("The continuity judge returned an empty fence.");
        }

        return candidate;
    }
}
