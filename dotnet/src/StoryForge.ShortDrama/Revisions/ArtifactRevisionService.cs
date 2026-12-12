using System.Text.Json;
using InferencePlatform.Contracts;
using InferencePlatform.Contracts.Models;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Episodes;

namespace StoryForge.ShortDrama.Revisions;

/// <summary>Generates one complete replacement text for an existing artifact.</summary>
public interface IArtifactRevisionService
{
    Task<ArtifactRevisionResult> ReviseAsync(
        ArtifactNode target,
        string targetText,
        string instruction,
        string reason,
        InferenceTarget? inferenceTarget = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Runs one non-streaming revision request. The response is treated as the
/// complete artifact text; an empty or truncated response is rejected rather
/// than stored as a partial revision.
/// </summary>
public sealed class ArtifactRevisionService : IArtifactRevisionService
{
    private readonly IInferenceServiceClient _client;
    private readonly TimeProvider _clock;

    public ArtifactRevisionService(IInferenceServiceClient client, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(clock);
        _client = client;
        _clock = clock;
    }

    public async Task<ArtifactRevisionResult> ReviseAsync(
        ArtifactNode target,
        string targetText,
        string instruction,
        string reason,
        InferenceTarget? inferenceTarget = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetText);
        ArgumentException.ThrowIfNullOrWhiteSpace(instruction);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        var messages = ArtifactRevisionPromptBuilder.Build(
            target, targetText, instruction, reason);
        var request = new InferenceRequest
        {
            Messages = messages,
            Model = inferenceTarget?.ModelId,
            Provider = inferenceTarget?.ProviderId,
            Selection = inferenceTarget?.SelectionCriteria,
            Parameters = new GenerationParameters
            {
                MaxTokens = ArtifactRevisionPromptBuilder.MaxTokensFor(targetText),
                Temperature = 0.2,
            },
        };

        var result = await _client.InferAsync(request, cancellationToken)
            .ConfigureAwait(false);
        if (result.FinishReason is not (FinishReason.Stop or FinishReason.Unknown))
        {
            throw new InvalidDataException(
                result.FinishReason == FinishReason.Length
                    ? "The revision stopped at the token limit; increase the output budget."
                    : $"The revision ended with finish reason {result.FinishReason}.");
        }

        var payload = result.Output.Structured is JsonElement structured
            ? structured.ValueKind == JsonValueKind.String
                ? structured.GetString()
                : structured.GetRawText()
            : result.Output.Text;
        var text = payload?.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new InvalidDataException("The revision returned no artifact text.");
        }

        return new ArtifactRevisionResult
        {
            Text = text,
            ContentHash = ArtifactContentHash.OfText(text),
            Provenance = new RevisionProvenance
            {
                ProviderId = result.ProviderId,
                ModelId = result.ModelId,
                RequestId = result.RequestId,
                PromptVersion = ArtifactRevisionPromptBuilder.Version,
                PromptHash = EpisodePromptBuilder.ComputeHash(messages),
                Usage = result.Usage,
            },
            CreatedAt = _clock.GetUtcNow(),
        };
    }
}

/// <summary>The generated replacement text and its provenance.</summary>
public sealed record ArtifactRevisionResult
{
    public required string Text { get; init; }

    public required string ContentHash { get; init; }

    public required RevisionProvenance Provenance { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }
}

/// <summary>The stable revision prompt and its output budget.</summary>
public static class ArtifactRevisionPromptBuilder
{
    public const string Version = "artifact-revision-v1";
    public const int MinTokens = 512;
    public const int MaxTokens = 8_000;

    public static int MaxTokensFor(string targetText)
    {
        var words = targetText.Split(
            (char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        return Math.Clamp((words * 2) + MinTokens, MinTokens, MaxTokens);
    }

    public static IReadOnlyList<ChatMessage> Build(
        ArtifactNode target,
        string targetText,
        string instruction,
        string reason)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetText);

        var system =
            "You revise one existing story artifact. Return only the complete revised\n"
            + "artifact text, with no explanation, commentary or surrounding code fence.\n"
            + "Preserve every detail the instruction does not require changing. Keep the\n"
            + "artifact's existing format, point of view and approximate length. Do not\n"
            + "invent facts that contradict the original. If the instruction conflicts\n"
            + "with the artifact, preserve the original and apply only the compatible part.";
        var user =
            $"ARTIFACT TYPE: {target.ArtifactType}\n"
            + $"REVISION INSTRUCTION: {instruction.Trim()}\n"
            + $"REASON: {reason.Trim()}\n"
            + "\nORIGINAL ARTIFACT\n"
            + targetText;

        return new[]
        {
            new ChatMessage { Role = MessageRole.System, Content = system },
            new ChatMessage { Role = MessageRole.User, Content = user },
        };
    }
}
