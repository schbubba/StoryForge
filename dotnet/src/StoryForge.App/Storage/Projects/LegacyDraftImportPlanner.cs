using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StoryForge.ShortDrama.Drafts;

namespace StoryForge.App.Storage.Projects;

/// <summary>One legacy draft that a future import could accept.</summary>
public sealed record LegacyDraftCandidate(
    string RecordPath,
    string RecordId,
    string Title,
    DateTimeOffset CreatedAt,
    string TextPath,
    string TextHash,
    long TextBytes,
    string? ProviderId,
    string? ModelId,
    int AttemptCount,
    int? Rating);

/// <summary>One record the planner could not accept, with a user-facing reason.</summary>
public sealed record LegacyDraftSkip(string RecordPath, string Reason);

/// <summary>One record that conflicts with another candidate.</summary>
public sealed record LegacyDraftConflict(string RecordPath, string Reason);

/// <summary>The complete result of scanning legacy drafts without writing anything.</summary>
public sealed record LegacyDraftImportPlan(
    int Scanned,
    IReadOnlyList<LegacyDraftCandidate> Importable,
    IReadOnlyList<LegacyDraftSkip> Skipped,
    IReadOnlyList<LegacyDraftConflict> Conflicts);

/// <summary>
/// Reads <c>record.json</c> files under a drafts directory and reports what a
/// future import would do. It never opens a project database and never writes.
/// </summary>
public sealed class LegacyDraftImportPlanner
{
    private const int MinimumRecordSchemaVersion = 1;

    public async Task<LegacyDraftImportPlan> PlanAsync(
        string draftsDirectory,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(draftsDirectory))
        {
            throw new ArgumentException("A drafts directory is required.", nameof(draftsDirectory));
        }

        var root = Path.GetFullPath(draftsDirectory);
        if (!System.IO.Directory.Exists(root))
        {
            throw new DirectoryNotFoundException(
                $"Drafts directory '{root}' does not exist.");
        }

        var records = DraftStore
            .EnumerateRecordFiles(root)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();

        var importable = new List<LegacyDraftCandidate>();
        var skipped = new List<LegacyDraftSkip>();
        var conflicts = new List<LegacyDraftConflict>();
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var recordPath in records)
        {
            cancellationToken.ThrowIfCancellationRequested();

            LegacyDraftReadResult result;
            try
            {
                result = await ReadAsync(recordPath, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or JsonException
                or FormatException or InvalidOperationException or ArgumentException
                or InvalidDataException)
            {
                skipped.Add(new LegacyDraftSkip(recordPath, exception.Message));
                continue;
            }

            if (result.Candidate is null)
            {
                skipped.Add(new LegacyDraftSkip(recordPath, result.SkipReason ?? "unusable record"));
                continue;
            }

            var candidate = result.Candidate;
            if (ids.TryGetValue(candidate.RecordId, out var existingId))
            {
                conflicts.Add(new LegacyDraftConflict(
                    recordPath,
                    $"duplicate record id '{candidate.RecordId}' already seen at '{existingId}'"));
                continue;
            }

            if (hashes.TryGetValue(candidate.TextHash, out var existingHash))
            {
                conflicts.Add(new LegacyDraftConflict(
                    recordPath,
                    $"draft text duplicates '{existingHash}'"));
                continue;
            }

            ids.Add(candidate.RecordId, recordPath);
            hashes.Add(candidate.TextHash, recordPath);
            importable.Add(candidate);
        }

        return new LegacyDraftImportPlan(
            records.Length,
            importable,
            skipped,
            conflicts);
    }

    private static async Task<LegacyDraftReadResult> ReadAsync(
        string recordPath,
        CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(recordPath)
            ?? throw new InvalidOperationException($"Cannot determine the directory for '{recordPath}'.");

        var json = await DraftStore.ReadRecordTextAsync(recordPath, cancellationToken)
            .ConfigureAwait(false);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        if (root.ValueKind != JsonValueKind.Object)
        {
            return LegacyDraftReadResult.Skip("record is not a JSON object");
        }

        var schemaVersion = MinimumRecordSchemaVersion;
        if (root.TryGetProperty("schemaVersion", out var schemaVersionElement))
        {
            if (schemaVersionElement.ValueKind != JsonValueKind.Number
                || !schemaVersionElement.TryGetInt32(out schemaVersion))
            {
                return LegacyDraftReadResult.Skip("record schemaVersion must be an integer");
            }
        }

        if (schemaVersion < MinimumRecordSchemaVersion
            || schemaVersion > DraftRecord.CurrentSchemaVersion)
        {
            return LegacyDraftReadResult.Skip(
                $"record schema {schemaVersion} is not supported "
                + $"(this build reads {MinimumRecordSchemaVersion}-{DraftRecord.CurrentSchemaVersion})");
        }

        var id = OptionalString(root, "id");
        if (string.IsNullOrWhiteSpace(id))
        {
            return LegacyDraftReadResult.Skip("record has no id");
        }

        var directoryName = Path.GetFileName(directory);
        if (!string.Equals(id, directoryName, StringComparison.Ordinal))
        {
            return LegacyDraftReadResult.Skip(
                $"record id '{id}' does not match directory '{directoryName}'");
        }

        if (!root.TryGetProperty("createdAt", out var createdAtElement)
            || createdAtElement.ValueKind != JsonValueKind.String
            || !DateTimeOffset.TryParse(
                createdAtElement.GetString(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var createdAt))
        {
            return LegacyDraftReadResult.Skip("record has an invalid createdAt");
        }

        if (!root.TryGetProperty("brief", out var brief)
            || brief.ValueKind != JsonValueKind.Object)
        {
            return LegacyDraftReadResult.Skip("record has no brief object");
        }

        var title = OptionalString(brief, "title");
        if (string.IsNullOrWhiteSpace(title))
        {
            return LegacyDraftReadResult.Skip("record brief has no title");
        }

        var draft = root.TryGetProperty("draft", out var draftElement)
            && draftElement.ValueKind == JsonValueKind.Object
                ? draftElement
                : default;

        var textFile = draft.ValueKind == JsonValueKind.Object
            ? OptionalString(draft, "textFile")
            : null;
        textFile = string.IsNullOrEmpty(textFile) ? "draft.md" : textFile;

        if (Path.IsPathRooted(textFile)
            || textFile.Split('/', '\\').Any(part => part == ".."))
        {
            return LegacyDraftReadResult.Skip(
                $"draft.textFile '{textFile}' must stay inside the record directory");
        }

        var recordDirectory = Path.GetFullPath(directory);
        var textPath = Path.GetFullPath(Path.Combine(recordDirectory, textFile));
        var prefix = recordDirectory.EndsWith(Path.DirectorySeparatorChar)
            ? recordDirectory
            : recordDirectory + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (!textPath.StartsWith(prefix, comparison))
        {
            return LegacyDraftReadResult.Skip(
                $"draft.textFile '{textFile}' resolves outside the record directory");
        }

        if (!File.Exists(textPath))
        {
            return LegacyDraftReadResult.Skip($"draft text '{textFile}' does not exist");
        }

        var bytes = await File.ReadAllBytesAsync(textPath, cancellationToken).ConfigureAwait(false);
        var text = Encoding.UTF8.GetString(bytes);
        if (string.IsNullOrWhiteSpace(text))
        {
            return LegacyDraftReadResult.Skip("draft text is empty");
        }

        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var attempts = root.TryGetProperty("attempts", out var attemptsElement)
            && attemptsElement.ValueKind == JsonValueKind.Array
                ? attemptsElement.GetArrayLength()
                : 0;
        var rating = root.TryGetProperty("rating", out var ratingElement)
            && ratingElement.ValueKind == JsonValueKind.Object
            && OptionalInt(ratingElement, "score") is int score
                ? score
                : (int?)null;

        return new LegacyDraftReadResult(
            new LegacyDraftCandidate(
                recordPath,
                id,
                title,
                createdAt,
                textPath,
                hash,
                bytes.LongLength,
                OptionalString(draft, "providerId"),
                OptionalString(draft, "modelId"),
                attempts,
                rating),
            null);
    }

    private static string? OptionalString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? OptionalInt(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var parsed)
            ? parsed
            : null;

    private sealed record LegacyDraftReadResult(
        LegacyDraftCandidate? Candidate,
        string? SkipReason)
    {
        public static LegacyDraftReadResult Skip(string reason) => new(null, reason);
    }
}
