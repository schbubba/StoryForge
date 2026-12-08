using System.Globalization;
using System.Text;
using System.Text.Json;

namespace StoryForge.Core.Artifacts;

/// <summary>How one line of a text diff relates to the two versions.</summary>
public enum DiffLineKind
{
    Context = 0,
    Added,
    Removed,
}

/// <summary>One line in a deterministic text diff.</summary>
public sealed record DiffLine(DiffLineKind Kind, string Text);

/// <summary>A line diff and its added/removed line counts.</summary>
public sealed record TextDiff(
    IReadOnlyList<DiffLine> Lines,
    int Added,
    int Removed)
{
    public bool HasChanges => Added > 0 || Removed > 0;
}

/// <summary>How one scalar field differs between two structured versions.</summary>
public enum FieldChangeKind
{
    Added = 0,
    Removed,
    Changed,
}

/// <summary>One field-level change in a structured artifact diff.</summary>
public sealed record FieldChange(
    FieldChangeKind Kind,
    string Path,
    string? OldValue,
    string? NewValue);

/// <summary>A field diff and the counts of every field state.</summary>
public sealed record StructuredDiff(
    IReadOnlyList<FieldChange> Changes,
    int Added,
    int Removed,
    int Changed,
    int Unchanged)
{
    public bool HasChanges => Added > 0 || Removed > 0 || Changed > 0;
}

/// <summary>
/// Deterministic diffs over artifact content. Text versions are compared line
/// by line; JSON-compatible structured versions are flattened to scalar field
/// paths so nested scenes, beats and arrays can be reviewed field by field.
/// </summary>
/// <remarks>
/// The result depends only on the two inputs. There is no model call, no
/// timestamps and no culture-sensitive formatting. Both a text diff and a word
/// diff refuse input above <see cref="MaxInputChars"/>, <see cref="MaxLines"/> or
/// <see cref="MaxPairs"/> so a large artifact cannot exhaust memory. The storage
/// layer refuses a text file above its own byte limit before it is read, so the
/// character cap here bounds the comparison itself, not the file read.
/// </remarks>
public static class ArtifactDiff
{
    /// <summary>Longest accepted input text, in characters, on either side.</summary>
    public const int MaxInputChars = 1024 * 1024;

    /// <summary>Most accepted lines, on either side of a text diff.</summary>
    public const int MaxLines = 20_000;

    /// <summary>Most accepted words, on either side of a word diff.</summary>
    public const int MaxWords = 20_000;

    /// <summary>
    /// Largest accepted comparison table. A full table of this many int cells is
    /// 16 MB; above it the diff is refused instead of allocating it.
    /// </summary>
    public const int MaxPairs = 4_000_000;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
    };

    /// <summary>Compares two texts line by line, ignoring only line-ending style.</summary>
    public static TextDiff Text(string oldText, string newText)
    {
        ArgumentNullException.ThrowIfNull(oldText);
        ArgumentNullException.ThrowIfNull(newText);

        EnsureWithinLimits(oldText, newText);
        var oldLines = SplitLines(oldText);
        var newLines = SplitLines(newText);
        EnsureCountsWithinLimit(
            oldLines.Length, newLines.Length, "lines", "line", MaxLines);
        EnsureTableWithinLimit(oldLines.Length, newLines.Length, "lines", "cells");
        var table = LongestCommonSubsequence(oldLines, newLines);
        var lines = new List<DiffLine>(oldLines.Length + newLines.Length);
        var added = 0;
        var removed = 0;
        var oldIndex = 0;
        var newIndex = 0;

        while (oldIndex < oldLines.Length || newIndex < newLines.Length)
        {
            if (oldIndex < oldLines.Length
                && newIndex < newLines.Length
                && string.Equals(
                    oldLines[oldIndex], newLines[newIndex], StringComparison.Ordinal))
            {
                lines.Add(new DiffLine(DiffLineKind.Context, oldLines[oldIndex]));
                oldIndex++;
                newIndex++;
                continue;
            }

            if (newIndex >= newLines.Length
                || (oldIndex < oldLines.Length
                    && table[oldIndex + 1, newIndex] >= table[oldIndex, newIndex + 1]))
            {
                lines.Add(new DiffLine(DiffLineKind.Removed, oldLines[oldIndex]));
                oldIndex++;
                removed++;
                continue;
            }

            lines.Add(new DiffLine(DiffLineKind.Added, newLines[newIndex]));
            newIndex++;
            added++;
        }

        return new TextDiff(lines, added, removed);
    }

    /// <summary>
    /// Renders a word-level diff for one line of prose so a small edit is not
    /// reported as replacing the whole line.
    /// </summary>
    public static string Inline(string oldText, string newText)
    {
        ArgumentNullException.ThrowIfNull(oldText);
        ArgumentNullException.ThrowIfNull(newText);

        EnsureWithinLimits(oldText, newText);
        var oldWords = SplitWords(oldText);
        var newWords = SplitWords(newText);
        EnsureCountsWithinLimit(
            oldWords.Length, newWords.Length, "words", "word", MaxWords);
        EnsureTableWithinLimit(oldWords.Length, newWords.Length, "words", "pairs");
        var table = LongestCommonSubsequence(oldWords, newWords);
        var text = new StringBuilder();
        var oldIndex = 0;
        var newIndex = 0;

        while (oldIndex < oldWords.Length || newIndex < newWords.Length)
        {
            if (oldIndex < oldWords.Length
                && newIndex < newWords.Length
                && string.Equals(
                    oldWords[oldIndex], newWords[newIndex], StringComparison.Ordinal))
            {
                Append(oldWords[oldIndex]);
                oldIndex++;
                newIndex++;
                continue;
            }

            if (newIndex >= newWords.Length
                || (oldIndex < oldWords.Length
                    && table[oldIndex + 1, newIndex] >= table[oldIndex, newIndex + 1]))
            {
                Append("[-" + oldWords[oldIndex] + "-]");
                oldIndex++;
                continue;
            }

            Append("{+" + newWords[newIndex] + "+}");
            newIndex++;
        }

        return text.ToString();

        void Append(string token)
        {
            if (text.Length > 0)
            {
                text.Append(' ');
            }

            text.Append(token);
        }
    }

    /// <summary>Compares two JSON values by scalar field path.</summary>
    public static StructuredDiff Structure(JsonElement oldValue, JsonElement newValue)
    {
        var oldFields = Flatten(oldValue, "$");
        var newFields = Flatten(newValue, "$");
        var oldByPath = oldFields.ToDictionary(field => field.Path, StringComparer.Ordinal);
        var newByPath = newFields.ToDictionary(field => field.Path, StringComparer.Ordinal);
        var paths = oldByPath.Keys
            .Concat(newByPath.Keys.Where(path => !oldByPath.ContainsKey(path)))
            .ToArray();
        var changes = new List<FieldChange>();
        var added = 0;
        var removed = 0;
        var changed = 0;
        var unchanged = 0;

        foreach (var path in paths)
        {
            var hasOld = oldByPath.TryGetValue(path, out var oldField);
            var hasNew = newByPath.TryGetValue(path, out var newField);
            if (hasOld && hasNew)
            {
                if (string.Equals(oldField!.Value, newField!.Value, StringComparison.Ordinal))
                {
                    unchanged++;
                    continue;
                }

                changes.Add(new FieldChange(
                    FieldChangeKind.Changed, path, oldField.Value, newField.Value));
                changed++;
                continue;
            }

            if (hasOld)
            {
                changes.Add(new FieldChange(
                    FieldChangeKind.Removed, path, oldField!.Value, null));
                removed++;
                continue;
            }

            changes.Add(new FieldChange(
                FieldChangeKind.Added, path, null, newField!.Value));
            added++;
        }

        return new StructuredDiff(changes, added, removed, changed, unchanged);
    }

    /// <summary>Compares two JSON texts by scalar field path.</summary>
    /// <exception cref="JsonException">Either text is not valid JSON.</exception>
    public static StructuredDiff Structure(string oldJson, string newJson)
    {
        ArgumentNullException.ThrowIfNull(oldJson);
        ArgumentNullException.ThrowIfNull(newJson);

        using var oldDocument = JsonDocument.Parse(oldJson);
        using var newDocument = JsonDocument.Parse(newJson);
        return Structure(oldDocument.RootElement, newDocument.RootElement);
    }

    /// <summary>
    /// Refuses input whose text alone is above the character limit, before any
    /// line or word split.
    /// </summary>
    private static void EnsureWithinLimits(string oldText, string newText)
    {
        var longest = Math.Max(oldText.Length, newText.Length);
        if (longest <= MaxInputChars)
        {
            return;
        }

        throw new InvalidDataException(
            $"Diff is too large: input is {Number(longest)} characters; "
            + $"the character limit is {Number(MaxInputChars)}.");
    }

    /// <summary>Refuses a side with more lines or words than its limit.</summary>
    private static void EnsureCountsWithinLimit(
        int oldCount,
        int newCount,
        string noun,
        string limitNoun,
        int limit)
    {
        var largest = Math.Max(oldCount, newCount);
        if (largest <= limit)
        {
            return;
        }

        throw new InvalidDataException(
            $"Diff is too large: {Number(largest)} {noun} exceeds "
            + $"the {limitNoun} limit of {Number(limit)}.");
    }

    /// <summary>
    /// Refuses a comparison table above <see cref="MaxPairs"/> cells, which is
    /// what bounds the memory a diff can allocate.
    /// </summary>
    private static void EnsureTableWithinLimit(
        int oldCount,
        int newCount,
        string noun,
        string unit)
    {
        var pairs = (long)(oldCount + 1) * (newCount + 1);
        if (pairs <= MaxPairs)
        {
            return;
        }

        throw new InvalidDataException(
            $"Diff is too large: {Number(oldCount)} x {Number(newCount)} {noun} "
            + $"needs {Number(pairs)} {unit}; the limit is {Number(MaxPairs)}.");
    }

    private static string Number(long value) =>
        value.ToString("N0", CultureInfo.InvariantCulture);

    private static string[] SplitWords(string text) =>
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static string[] SplitLines(string text)
    {
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        if (normalized.Length == 0)
        {
            return Array.Empty<string>();
        }

        if (normalized.EndsWith('\n'))
        {
            normalized = normalized[..^1];
        }

        return normalized.Split('\n');
    }

    private static int[,] LongestCommonSubsequence(string[] left, string[] right)
    {
        var table = new int[left.Length + 1, right.Length + 1];
        for (var leftIndex = left.Length - 1; leftIndex >= 0; leftIndex--)
        {
            for (var rightIndex = right.Length - 1; rightIndex >= 0; rightIndex--)
            {
                table[leftIndex, rightIndex] = string.Equals(
                    left[leftIndex], right[rightIndex], StringComparison.Ordinal)
                    ? table[leftIndex + 1, rightIndex + 1] + 1
                    : Math.Max(table[leftIndex + 1, rightIndex], table[leftIndex, rightIndex + 1]);
            }
        }

        return table;
    }

    private static List<FieldValue> Flatten(JsonElement value, string path)
    {
        var fields = new List<FieldValue>();
        FlattenInto(value, path, fields);
        return fields;
    }

    private static void FlattenInto(JsonElement value, string path, List<FieldValue> fields)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                var properties = value.EnumerateObject()
                    .OrderBy(property => property.Name, StringComparer.Ordinal)
                    .ToArray();
                if (properties.Length == 0)
                {
                    fields.Add(new FieldValue(path, "{}"));
                    return;
                }

                foreach (var property in properties)
                {
                    FlattenInto(
                        property.Value,
                        path == "$" ? property.Name : path + "." + property.Name,
                        fields);
                }

                return;

            case JsonValueKind.Array:
                var items = value.EnumerateArray().ToArray();
                if (items.Length == 0)
                {
                    fields.Add(new FieldValue(path, "[]"));
                    return;
                }

                for (var index = 0; index < items.Length; index++)
                {
                    FlattenInto(items[index], $"{path}[{index}]", fields);
                }

                return;

            case JsonValueKind.String:
                fields.Add(new FieldValue(path, JsonSerializer.Serialize(
                    value.GetString(), JsonOptions)));
                return;

            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                fields.Add(new FieldValue(path, "null"));
                return;

            default:
                fields.Add(new FieldValue(path, value.GetRawText()));
                return;
        }
    }

    private sealed record FieldValue(string Path, string Value);
}
