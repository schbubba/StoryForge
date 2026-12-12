using System.Text.Json;
using System.Text.RegularExpressions;

namespace StoryForge.ShortDrama.Tools;

/// <summary>
/// Finds canon character names in draft text. This is deterministic, read-only
/// and does not infer unnamed characters; its useful output is the exact
/// mention count and short evidence for each bible character.
/// </summary>
public sealed class CharacterExtractionTool : IStoryTool
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static readonly Regex SentenceBoundary = new(
        @"(?<=[.!?])\s+|\r?\n+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public StoryToolDescriptor Descriptor { get; } = StoryToolDescriptor.Create(
        "character-extraction",
        "1",
        "Extracts canon character mentions and evidence from generated text.",
        new[] { "read-only", "deterministic", "canon" });

    public Task<StoryToolOutput> RunAsync(
        StoryToolRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();

        var sentences = SentenceBoundary
            .Split(request.Text)
            .Select(sentence => sentence.Trim())
            .Where(sentence => sentence.Length > 0)
            .ToArray();

        var characters = new List<ExtractedCharacter>();
        foreach (var character in request.Bible.Characters)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var expression = new Regex(
                $@"\b{Regex.Escape(character.Name)}\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            var mentions = expression.Matches(request.Text).Count;
            if (mentions == 0)
            {
                continue;
            }

            var evidence = sentences
                .Where(sentence => expression.IsMatch(sentence))
                .Take(3)
                .Select(sentence => sentence.Length <= 400 ? sentence : sentence[..400])
                .ToArray();
            characters.Add(new ExtractedCharacter(
                character.Id,
                character.Name,
                mentions,
                evidence));
        }

        var payload = new CharacterExtractionResult(1, characters);
        var totalMentions = characters.Sum(character => character.Mentions);
        return Task.FromResult(new StoryToolOutput
        {
            Summary = characters.Count == 0
                ? "No canon characters were mentioned."
                : $"Found {characters.Count} canon character(s) with {totalMentions} mention(s).",
            ResultJson = JsonSerializer.Serialize(payload, JsonOptions),
        });
    }

    private sealed record CharacterExtractionResult(
        int SchemaVersion,
        IReadOnlyList<ExtractedCharacter> Characters);

    private sealed record ExtractedCharacter(
        string Id,
        string Name,
        int Mentions,
        IReadOnlyList<string> Evidence);
}
