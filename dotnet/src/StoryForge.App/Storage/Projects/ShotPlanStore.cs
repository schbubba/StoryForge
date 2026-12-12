using System.Text.Json;
using StoryForge.ShortDrama.Shots;

namespace StoryForge.App.Storage.Projects;

/// <summary>A loaded shot plan and the files that hold it.</summary>
public sealed record StoredShotPlan(string Directory, string Path, string MarkdownPath, ShotPlan Plan);

/// <summary>
/// Stores <c>shots.json</c> and <c>shots.md</c> beside <c>scene-plan.json</c>.
/// A plan built from another scene plan is refused instead of overwritten, so a
/// regenerated scene plan cannot silently inherit stale shots.
/// </summary>
public sealed class ShotPlanStore
{
    public const string FileName = "shots.json";
    public const string MarkdownFileName = "shots.md";
    public const int SchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    /// <summary>Writes the plan, replacing an earlier plan from the same scene plan.</summary>
    /// <exception cref="InvalidDataException">
    /// An existing plan was built from a different scene plan.
    /// </exception>
    public async Task<StoredShotPlan> SaveAsync(
        string outlineDirectory,
        ShotPlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outlineDirectory);
        ArgumentNullException.ThrowIfNull(plan);

        Directory.CreateDirectory(outlineDirectory);
        var path = System.IO.Path.Combine(outlineDirectory, FileName);
        if (File.Exists(path))
        {
            var existing = await LoadAsync(outlineDirectory, cancellationToken)
                .ConfigureAwait(false);
            if (!string.Equals(
                existing.Plan.ScenePlanHash, plan.ScenePlanHash, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    "The stored shot plan was built from another scene plan; "
                    + "regenerate the scene plan or remove the old shots first.");
            }
        }

        var markdownPath = System.IO.Path.Combine(outlineDirectory, MarkdownFileName);
        var document = new StoredDocument(
            SchemaVersion,
            plan.ScenePlanHash,
            plan.StyleBibleHash,
            plan.Hash(),
            plan.Shots);

        await WriteAtomicallyAsync(
                path,
                JsonSerializer.Serialize(document, JsonOptions),
                cancellationToken)
            .ConfigureAwait(false);
        await WriteAtomicallyAsync(markdownPath, plan.RenderMarkdown(), cancellationToken)
            .ConfigureAwait(false);

        return new StoredShotPlan(outlineDirectory, path, markdownPath, plan);
    }

    /// <summary>Loads the shot plan stored in one outline record.</summary>
    /// <exception cref="InvalidDataException">
    /// The file is missing, malformed, from another schema or does not match its hash.
    /// </exception>
    public async Task<StoredShotPlan> LoadAsync(
        string outlineDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outlineDirectory);

        var path = System.IO.Path.Combine(outlineDirectory, FileName);
        if (!File.Exists(path))
        {
            throw new InvalidDataException(
                $"Outline '{outlineDirectory}' has no shot plan; run "
                + "'episode shots plan' first.");
        }

        StoredDocument document;
        try
        {
            document = JsonSerializer.Deserialize<StoredDocument>(
                    await File.ReadAllTextAsync(path, cancellationToken)
                        .ConfigureAwait(false),
                    JsonOptions)
                ?? throw new InvalidDataException($"Shot plan '{path}' is empty.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"Shot plan '{path}' is not valid JSON.", exception);
        }

        if (document.SchemaVersion != SchemaVersion)
        {
            throw new InvalidDataException(
                $"Shot plan '{path}' has schema version {document.SchemaVersion}; "
                + $"expected {SchemaVersion}.");
        }

        if (document.Shots is null)
        {
            throw new InvalidDataException($"Shot plan '{path}' has no shots.");
        }

        var plan = new ShotPlan
        {
            ScenePlanHash = document.ScenePlanHash,
            StyleBibleHash = document.StyleBibleHash,
            Shots = document.Shots,
        };
        if (!string.Equals(plan.Hash(), document.PlanHash, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Shot plan '{path}' does not match its stored hash.");
        }

        var markdownPath = System.IO.Path.Combine(outlineDirectory, MarkdownFileName);
        return new StoredShotPlan(outlineDirectory, path, markdownPath, plan);
    }

    private static async Task WriteAtomicallyAsync(
        string path,
        string content,
        CancellationToken cancellationToken)
    {
        var temporary = $"{path}.tmp-{Guid.NewGuid():N}";
        await File.WriteAllTextAsync(temporary, content, cancellationToken)
            .ConfigureAwait(false);
        File.Move(temporary, path, overwrite: true);
    }

    private sealed record StoredDocument(
        int SchemaVersion,
        string ScenePlanHash,
        string StyleBibleHash,
        string PlanHash,
        IReadOnlyList<Shot>? Shots);
}
