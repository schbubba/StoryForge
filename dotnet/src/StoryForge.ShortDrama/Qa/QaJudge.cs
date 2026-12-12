using System.Text.Json;
using InferencePlatform.Contracts;
using InferencePlatform.Contracts.Models;
using StoryForge.Core.Common;
using StoryForge.ShortDrama.Episodes;

namespace StoryForge.ShortDrama.Qa;

/// <summary>Produces a scored judgment for one saved artifact.</summary>
public interface IQaJudge
{
    Task<QaJudgment> JudgeAsync(
        EpisodeBrief brief,
        string text,
        InferenceTarget? target = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Runs the rubric through one non-streaming inference request. The response is
/// parsed and validated before it can become a <see cref="QaJudgment"/>; a
/// malformed answer is rejected instead of repaired or stored.
/// </summary>
public sealed class QaJudge : IQaJudge
{
    private readonly IInferenceServiceClient _client;
    private readonly TimeProvider _clock;

    public QaJudge(IInferenceServiceClient client, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(clock);
        _client = client;
        _clock = clock;
    }

    public async Task<QaJudgment> JudgeAsync(
        EpisodeBrief brief,
        string text,
        InferenceTarget? target = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(brief);
        ArgumentNullException.ThrowIfNull(text);

        var messages = QaJudgePromptBuilder.Build(brief, text);
        var request = new InferenceRequest
        {
            Messages = messages,
            Model = target?.ModelId,
            Provider = target?.ProviderId,
            Selection = target?.SelectionCriteria,
            Parameters = new GenerationParameters
            {
                MaxTokens = QaJudgePromptBuilder.MaxTokens,
                Temperature = 0,
            },
        };

        var result = await _client.InferAsync(request, cancellationToken)
            .ConfigureAwait(false);
        if (result.FinishReason is not (FinishReason.Stop or FinishReason.Unknown))
        {
            throw new InvalidDataException(
                result.FinishReason == FinishReason.Length
                    ? "The judge response stopped at the token limit; increase the output budget."
                    : $"The judge response ended with finish reason {result.FinishReason}.");
        }

        var payload = result.Output.Structured is JsonElement structured
            ? structured.ValueKind == JsonValueKind.String
                ? structured.GetString()
                : structured.GetRawText()
            : result.Output.Text;
        var judged = QaJudgeResponseParser.Parse(payload ?? string.Empty);

        return new QaJudgment
        {
            ProviderId = result.ProviderId,
            ModelId = result.ModelId,
            RequestId = result.RequestId,
            PromptVersion = QaJudgePromptBuilder.Version,
            PromptHash = EpisodePromptBuilder.ComputeHash(messages),
            JudgedAt = _clock.GetUtcNow(),
            Summary = judged.Summary,
            Dimensions = judged.Dimensions,
            Usage = result.Usage,
        };
    }
}

/// <summary>One judged dimension and what it is meant to measure.</summary>
public sealed record QaRubricDimension(string Name, string Description);

/// <summary>The rubric prompt and its stable version.</summary>
public static class QaJudgePromptBuilder
{
    public const string Version = "qa-judge-v1";

    public const int MaxTokens = 1400;

    public static readonly IReadOnlyList<QaRubricDimension> Rubric = new[]
    {
        new QaRubricDimension(
            "coherence", "causal clarity, continuity and a complete arc"),
        new QaRubricDimension(
            "characterConsistency", "behaviour, voice and knowledge match the brief"),
        new QaRubricDimension(
            "dialogue", "dialogue sounds intentional, distinct and natural"),
        new QaRubricDimension(
            "pacing", "scenes and information are weighted for the target length"),
        new QaRubricDimension(
            "briefAdherence", "premise, tone, cast and explicit constraints are honoured"),
    };

    public static IReadOnlyList<string> DimensionNames { get; } =
        Rubric.Select(dimension => dimension.Name).ToArray();

    /// <summary>Builds a deterministic judge conversation for one artifact.</summary>
    public static IReadOnlyList<ChatMessage> Build(EpisodeBrief brief, string text)
    {
        ArgumentNullException.ThrowIfNull(brief);
        ArgumentNullException.ThrowIfNull(text);

        var instructions =
            "You are a strict story editor evaluating one artifact against its brief.\n"
            + "Use only evidence present in the brief and the artifact. Do not rewrite,\n"
            + "approve, reject or invent content.\n"
            + "Score each dimension from 1 (failing) to 5 (excellent):\n"
            + string.Join("\n", Rubric.Select(dimension =>
                $"- {dimension.Name}: {dimension.Description}."))
            + "\nEvery score needs a short quote or concrete reference from the artifact.\n"
            + "Return only one JSON object with no markdown fences or commentary.\n"
            + "The object must have exactly these keys:\n"
            + "\"summary\": a concise overall assessment.\n"
            + "\"dimensions\": an array with exactly one object for each dimension name above.\n"
            + "Each dimension object has \"name\", \"score\" (integer 1-5), and \"evidence\".";
        var user =
            "BRIEF\n"
            + QaJudgePromptBuilder.RenderBrief(brief)
            + "\nARTIFACT\n"
            + text;

        return new[]
        {
            new ChatMessage { Role = MessageRole.System, Content = instructions },
            new ChatMessage { Role = MessageRole.User, Content = user },
        };
    }

    private static string RenderBrief(EpisodeBrief brief)
    {
        var lines = new List<string>
        {
            $"Title: {PromptText.Inline(brief.Title)}",
            $"Premise: {PromptText.Inline(brief.Premise)}",
        };
        if (!string.IsNullOrWhiteSpace(brief.Tone))
        {
            lines.Add($"Tone: {PromptText.Inline(brief.Tone)}");
        }

        if (brief.Length is not null)
        {
            var parts = new List<string>();
            if (brief.Length.TargetMinutes is int minutes)
            {
                parts.Add($"{minutes} minutes");
            }

            if (brief.Length.TargetWords is int words)
            {
                parts.Add($"{words} words");
            }

            if (parts.Count > 0)
            {
                lines.Add("Length: " + string.Join(", ", parts));
            }
        }

        if (brief.Cast.Count > 0)
        {
            lines.Add("Cast: " + string.Join(
                "; ",
                brief.Cast.Select(member =>
                    string.IsNullOrWhiteSpace(member.Role)
                        ? PromptText.Inline(member.Name)
                        : $"{PromptText.Inline(member.Name)} ({PromptText.Inline(member.Role)})")));
        }

        if (brief.Constraints.Count > 0)
        {
            lines.Add("Constraints: " + string.Join(
                "; ", brief.Constraints.Select(PromptText.Inline)));
        }

        if (brief.BannedTerms.Count > 0)
        {
            lines.Add("Banned terms: " + string.Join(
                ", ", brief.BannedTerms.Select(PromptText.Inline)));
        }

        if (brief.RequiredMentions.Count > 0)
        {
            lines.Add("Required mentions: " + string.Join(
                ", ", brief.RequiredMentions.Select(PromptText.Inline)));
        }

        return string.Join('\n', lines) + "\n";
    }
}

/// <summary>The validated content of one judge response.</summary>
public sealed record QaJudgeResponse(
    string Summary,
    IReadOnlyList<QaJudgeDimension> Dimensions);

/// <summary>Strictly parses the judge's JSON object.</summary>
public static class QaJudgeResponseParser
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public static QaJudgeResponse Parse(string payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            throw new InvalidDataException("The judge returned no JSON.");
        }

        var json = StripFence(payload.Trim());
        JudgePayload? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<JudgePayload>(json, JsonOptions);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"The judge returned malformed JSON: {exception.Message}", exception);
        }

        if (parsed is null
            || string.IsNullOrWhiteSpace(parsed.Summary)
            || parsed.Dimensions is null)
        {
            throw new InvalidDataException(
                "The judge response must contain a summary and dimensions.");
        }

        var dimensions = new List<QaJudgeDimension>();
        foreach (var item in parsed.Dimensions)
        {
            if (item is null
                || string.IsNullOrWhiteSpace(item.Name)
                || string.IsNullOrWhiteSpace(item.Evidence))
            {
                throw new InvalidDataException(
                    "Every judge dimension needs a name and evidence.");
            }

            try
            {
                dimensions.Add(QaJudgeDimension.Create(item.Name, item.Score, item.Evidence));
            }
            catch (ArgumentException exception)
            {
                throw new InvalidDataException(
                    "The judge returned an invalid dimension: " + exception.Message, exception);
            }
        }

        var expected = QaJudgePromptBuilder.DimensionNames;
        if (dimensions.Count != expected.Count
            || expected.Any(name => dimensions.All(dimension =>
                !string.Equals(dimension.Name, name, StringComparison.Ordinal))))
        {
            throw new InvalidDataException(
                "The judge response must contain exactly these dimensions: "
                + string.Join(", ", expected) + ".");
        }

        return new QaJudgeResponse(parsed.Summary.Trim(), dimensions);
    }

    private static string StripFence(string payload)
    {
        if (!payload.StartsWith("```", StringComparison.Ordinal))
        {
            return payload;
        }

        var firstLine = payload.IndexOf('\n');
        var end = payload.LastIndexOf("```", StringComparison.Ordinal);
        if (firstLine < 0 || end <= firstLine)
        {
            throw new InvalidDataException("The judge returned an unterminated JSON fence.");
        }

        if (!string.IsNullOrWhiteSpace(payload[(end + 3)..]))
        {
            throw new InvalidDataException(
                "The judge returned text after its JSON object.");
        }

        return payload[(firstLine + 1)..end].Trim();
    }

    private sealed record JudgePayload(string? Summary, IReadOnlyList<JudgeDimensionPayload?>? Dimensions);

    private sealed record JudgeDimensionPayload(string? Name, int Score, string? Evidence);
}
