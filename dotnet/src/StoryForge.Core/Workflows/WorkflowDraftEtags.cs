namespace StoryForge.Core.Workflows;

/// <summary>Strong draft validators used by reads and conditional saves.</summary>
public static class WorkflowDraftEtags
{
    /// <summary>The current ETag of one stored builder draft.</summary>
    public static string For(string draftId, DateTimeOffset updatedAt) =>
        $"\"{draftId}-{updatedAt.ToUniversalTime().Ticks:x}\"";

    /// <summary>
    /// A missing If-Match is no precondition, so an older client keeps working.
    /// A present value must name the current state.
    /// </summary>
    public static bool MatchesIfMatch(string? header, string etag)
    {
        if (string.IsNullOrWhiteSpace(header) || header.Trim() == "*")
        {
            return true;
        }

        return header
            .Split(',')
            .Any(value => string.Equals(value.Trim(), etag, StringComparison.Ordinal));
    }
}
