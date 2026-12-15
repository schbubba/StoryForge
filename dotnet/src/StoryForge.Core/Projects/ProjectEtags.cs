namespace StoryForge.Core.Projects;

/// <summary>Strong project validators used by reads and conditional writes.</summary>
public static class ProjectEtags
{
    /// <summary>The current ETag of one stored project.</summary>
    public static string For(ProjectRecord project) =>
        For(project.ProjectId, project.UpdatedAt);

    /// <summary>The ETag for a project id and update time.</summary>
    public static string For(string projectId, DateTimeOffset updatedAt) =>
        $"\"{projectId}-{updatedAt.ToUniversalTime().Ticks:x}\"";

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
