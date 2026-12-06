using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using StoryForge.Core.Drafts;
using StoryForge.Core.Episodes;

namespace StoryForge.App.Storage;

/// <summary>
/// Writes one directory per drafting run: <c>draft.md</c> for the text and
/// <c>record.json</c> for the brief, provenance, lint result and prompt version.
/// </summary>
/// <remarks>
/// Files are deliberate for now. History, diffing and comparison need no schema,
/// and the record shape can settle before a database commits to it.
/// </remarks>
public sealed class DraftStore
{
    private const string TextFileName = "draft.md";
    private const string RecordFileName = "record.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _root;
    private readonly TimeProvider _clock;

    public DraftStore(DraftStoreOptions options, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(clock);

        if (string.IsNullOrWhiteSpace(options.Directory))
        {
            throw new ArgumentException("A drafts directory is required.", nameof(options));
        }

        _root = Path.GetFullPath(options.Directory);
        _clock = clock;
    }

    /// <summary>Writes the draft and its record, returning where they landed.</summary>
    public async Task<StoredDraft> SaveAsync(
        EpisodeBrief brief,
        EpisodeDraft draft,
        LintReport lint,
        string promptVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(brief);
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(lint);
        ArgumentException.ThrowIfNullOrWhiteSpace(promptVersion);

        var now = _clock.GetUtcNow();
        var directory = UniqueDirectory(now, draft.RequestId);
        Directory.CreateDirectory(directory);

        var textPath = Path.Combine(directory, TextFileName);
        var recordPath = Path.Combine(directory, RecordFileName);

        await File.WriteAllTextAsync(textPath, draft.Text, cancellationToken).ConfigureAwait(false);

        var record = new DraftRecord
        {
            Id = Path.GetFileName(directory),
            CreatedAt = now,
            PromptVersion = promptVersion,
            Brief = brief,
            Draft = draft,
            Lint = lint,
        };

        await File.WriteAllTextAsync(
                recordPath,
                JsonSerializer.Serialize(ToDocument(record, TextFileName), JsonOptions),
                cancellationToken)
            .ConfigureAwait(false);

        return new StoredDraft(directory, recordPath, textPath, record);
    }

    private string UniqueDirectory(DateTimeOffset now, string requestId)
    {
        var stamp = now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var baseName = $"{stamp}-{Suffix(requestId)}";
        var candidate = Path.Combine(_root, baseName);

        var attempt = 1;
        while (Directory.Exists(candidate))
        {
            attempt++;
            candidate = Path.Combine(_root, $"{baseName}-{attempt.ToString(CultureInfo.InvariantCulture)}");
        }

        return candidate;
    }

    private static string Suffix(string requestId)
    {
        var cleaned = new string(requestId.Where(char.IsLetterOrDigit).ToArray());
        if (cleaned.Length == 0)
        {
            return "draft";
        }

        var tail = cleaned.Length <= 8 ? cleaned : cleaned[^8..];
        return tail.ToLowerInvariant();
    }

    private static StoredRecordDocument ToDocument(DraftRecord record, string textFile) => new(
        record.SchemaVersion,
        record.Id,
        record.CreatedAt,
        record.PromptVersion,
        new StoredBriefDocument(
            record.Brief.Title,
            record.Brief.Premise,
            record.Brief.Tone,
            record.Brief.Length is null
                ? null
                : new StoredLengthDocument(
                    record.Brief.Length.TargetMinutes,
                    record.Brief.Length.TargetWords),
            record.Brief.Cast
                .Select(member => new StoredCastDocument(member.Name, member.Role, member.Description))
                .ToArray(),
            record.Brief.Constraints.ToArray()),
        new StoredDraftDocument(
            record.Draft.ProviderId,
            record.Draft.ModelId,
            record.Draft.RequestId,
            record.Draft.FinishReason.ToString(),
            record.Draft.Usage is null
                ? null
                : new StoredUsageDocument(
                    record.Draft.Usage.PromptTokens,
                    record.Draft.Usage.CompletionTokens,
                    record.Draft.Usage.TotalTokens),
            record.Draft.CreatedAt,
            textFile),
        new StoredLintDocument(
            record.Lint.Passed,
            record.Lint.WordCount,
            record.Lint.TargetWordCount,
            record.Lint.Findings
                .Select(finding => new StoredFindingDocument(
                    finding.Code,
                    finding.Severity.ToString(),
                    finding.Message))
                .ToArray()));
}

internal sealed record StoredRecordDocument(
    int SchemaVersion,
    string Id,
    DateTimeOffset CreatedAt,
    string PromptVersion,
    StoredBriefDocument Brief,
    StoredDraftDocument Draft,
    StoredLintDocument Lint);

internal sealed record StoredBriefDocument(
    string Title,
    string Premise,
    string? Tone,
    StoredLengthDocument? Length,
    IReadOnlyList<StoredCastDocument> Cast,
    IReadOnlyList<string> Constraints);

internal sealed record StoredLengthDocument(int? TargetMinutes, int? TargetWords);

internal sealed record StoredCastDocument(string Name, string? Role, string? Description);

internal sealed record StoredDraftDocument(
    string ProviderId,
    string ModelId,
    string RequestId,
    string FinishReason,
    StoredUsageDocument? Usage,
    DateTimeOffset CreatedAt,
    string TextFile);

internal sealed record StoredUsageDocument(int PromptTokens, int CompletionTokens, int TotalTokens);

internal sealed record StoredLintDocument(
    bool Passed,
    int WordCount,
    int? TargetWordCount,
    IReadOnlyList<StoredFindingDocument> Findings);

internal sealed record StoredFindingDocument(string Code, string Severity, string Message);
