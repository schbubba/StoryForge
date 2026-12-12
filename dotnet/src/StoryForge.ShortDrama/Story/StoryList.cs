using StoryForge.Core.Common;

namespace StoryForge.ShortDrama.Story;

/// <summary>Validation shared by story-bible list fields.</summary>
internal static class StoryList
{
    /// <summary>
    /// Trims and validates up to <paramref name="maxCount"/> non-empty entries,
    /// dropping case-insensitive duplicates while preserving first-seen order.
    /// </summary>
    internal static IReadOnlyList<string> Validate(
        IEnumerable<string>? values,
        string parameter,
        string label,
        int maxCount,
        int maxLength)
    {
        if (values is null)
        {
            return Array.Empty<string>();
        }

        var items = values.ToArray();
        if (items.Length > maxCount)
        {
            throw new ArgumentOutOfRangeException(
                parameter,
                items.Length,
                $"At most {maxCount} {label.ToLowerInvariant()} entries are accepted.");
        }

        var result = new List<string>(items.Length);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < items.Length; index++)
        {
            var value = TextValue.Required(
                items[index],
                parameter,
                $"{label} {index + 1}",
                maxLength);
            if (seen.Add(value))
            {
                result.Add(value);
            }
        }

        return result.AsReadOnly();
    }
}
