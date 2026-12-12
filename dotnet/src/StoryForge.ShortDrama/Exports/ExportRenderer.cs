using System.Globalization;
using System.Text;
using System.Text.Json;

namespace StoryForge.ShortDrama.Exports;

/// <summary>
/// Deterministic renderers for approved episode and season documents. They never
/// call a model and never rewrite the stored artifact text.
/// </summary>
public static class ExportRenderer
{
    /// <summary>Renders one approved episode in its profile's format.</summary>
    public static string RenderEpisode(EpisodeExportMetadata metadata, string body)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(body);

        return metadata.Profile.Format switch
        {
            ExportFormat.Markdown => RenderEpisodeMarkdown(metadata, body),
            ExportFormat.Fountain => RenderEpisodeFountain(metadata, body),
            _ => throw new ArgumentOutOfRangeException(
                nameof(metadata), metadata.Profile.Format, "Unsupported export format."),
        };
    }

    /// <summary>
    /// Renders a season in hierarchy order. Every episode must already be approved;
    /// the caller rejects the season before rendering when one is not.
    /// </summary>
    public static string RenderSeason(
        string projectId,
        string projectTitle,
        string seasonId,
        string seasonTitle,
        IReadOnlyList<(EpisodeExportMetadata Metadata, string Body)> episodes,
        ExportProfile profile,
        ProjectCredits credits,
        DateTimeOffset exportedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectTitle);
        ArgumentException.ThrowIfNullOrWhiteSpace(seasonId);
        ArgumentException.ThrowIfNullOrWhiteSpace(seasonTitle);
        ArgumentNullException.ThrowIfNull(episodes);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(credits);

        if (episodes.Count == 0)
        {
            throw new ArgumentException("A season export needs at least one episode.", nameof(episodes));
        }

        return profile.Format switch
        {
            ExportFormat.Markdown => RenderSeasonMarkdown(
                projectId, projectTitle, seasonId, seasonTitle, episodes,
                profile, credits, exportedAt),
            ExportFormat.Fountain => RenderSeasonFountain(
                projectId, projectTitle, seasonId, seasonTitle, episodes,
                profile, credits, exportedAt),
            _ => throw new ArgumentOutOfRangeException(
                nameof(profile), profile.Format, "Unsupported export format."),
        };
    }

    private static string RenderEpisodeMarkdown(EpisodeExportMetadata metadata, string body)
    {
        var builder = new StringBuilder();
        AppendMarkdownHeader(builder, metadata);
        builder.Append('\n');
        builder.Append("# ").Append(metadata.EpisodeTitle).Append("\n\n");
        if (metadata.Profile.IncludeCredits)
        {
            AppendMarkdownCredits(builder, metadata.Credits);
        }

        AppendMarkdownMarker(builder, metadata.Profile);
        AppendNormalizedBody(builder, body);
        if (metadata.Profile.IncludeCredits && metadata.Credits.RollingCredits)
        {
            AppendMarkdownRollingCredits(builder, metadata.Credits);
        }

        return builder.ToString();
    }

    private static string RenderEpisodeFountain(EpisodeExportMetadata metadata, string body)
    {
        var builder = new StringBuilder();
        AppendFountainTitlePage(builder, metadata);
        builder.Append('\n');
        if (metadata.Profile.IncludeCredits)
        {
            AppendFountainCredits(builder, metadata.Credits);
        }

        AppendFountainMarker(builder, metadata.Profile);
        AppendFountainBody(builder, body);
        if (metadata.Profile.IncludeCredits && metadata.Credits.RollingCredits)
        {
            AppendFountainRollingCredits(builder, metadata.Credits);
        }

        return builder.ToString();
    }

    private static string RenderSeasonMarkdown(
        string projectId,
        string projectTitle,
        string seasonId,
        string seasonTitle,
        IReadOnlyList<(EpisodeExportMetadata Metadata, string Body)> episodes,
        ExportProfile profile,
        ProjectCredits credits,
        DateTimeOffset exportedAt)
    {
        var builder = new StringBuilder();
        builder.Append("---\n");
        AppendScalar(builder, "project", projectId);
        AppendScalar(builder, "projectTitle", projectTitle);
        AppendScalar(builder, "season", seasonId);
        AppendScalar(builder, "seasonTitle", seasonTitle);
        AppendScalar(builder, "episodes", episodes.Count.ToString(CultureInfo.InvariantCulture));
        AppendScalar(builder, "profile", profile.Name);
        AppendScalar(builder, "format", "markdown");
        AppendScalar(builder, "exportedAt", FormatTimestamp(exportedAt));
        builder.Append("---\n\n");
        builder.Append("# ").Append(seasonTitle).Append("\n\n");
        if (profile.IncludeCredits)
        {
            AppendMarkdownCredits(builder, credits);
        }

        for (var index = 0; index < episodes.Count; index++)
        {
            var (metadata, body) = episodes[index];
            builder.Append("## ")
                .Append((index + 1).ToString(CultureInfo.InvariantCulture))
                .Append(". ")
                .Append(metadata.EpisodeTitle)
                .Append("\n\n");
            builder.Append("- episode: ").Append(metadata.EpisodeId).Append('\n');
            builder.Append("- artifact: ").Append(metadata.Artifact).Append('\n');
            if (metadata.ContentHash is string hash)
            {
                builder.Append("- contentHash: ").Append(hash).Append('\n');
            }

            builder.Append("- approved: true\n\n");
            if (profile.InsertionMarker is string marker)
            {
                builder.Append("<!-- insertion: ").Append(marker).Append(" -->\n\n");
            }

            AppendNormalizedBody(builder, body);
            builder.Append('\n');
        }

        if (profile.IncludeCredits && credits.RollingCredits)
        {
            AppendMarkdownRollingCredits(builder, credits);
        }

        return builder.ToString();
    }

    private static string RenderSeasonFountain(
        string projectId,
        string projectTitle,
        string seasonId,
        string seasonTitle,
        IReadOnlyList<(EpisodeExportMetadata Metadata, string Body)> episodes,
        ExportProfile profile,
        ProjectCredits credits,
        DateTimeOffset exportedAt)
    {
        var builder = new StringBuilder();
        builder.Append("Title: ").Append(EscapeTitlePage(seasonTitle)).Append('\n');
        builder.Append("Author: ").Append(EscapeTitlePage(projectTitle)).Append('\n');
        builder.Append("Draft date: ").Append(FormatTimestamp(exportedAt)).Append('\n');
        builder.Append("Source: ").Append(EscapeTitlePage(projectId)).Append(" / ")
            .Append(EscapeTitlePage(seasonId)).Append('\n');
        builder.Append("Profile: ").Append(profile.Name).Append('\n');
        if (profile.IncludeCredits)
        {
            foreach (var credit in credits.Entries)
            {
                builder.Append("Credit: ")
                    .Append(EscapeTitlePage($"{credit.Role}: {credit.Name}"))
                    .Append('\n');
            }
        }

        builder.Append('\n');
        for (var index = 0; index < episodes.Count; index++)
        {
            var (metadata, body) = episodes[index];
            if (index > 0)
            {
                builder.Append("===\n\n");
            }

            builder.Append("> ")
                .Append(metadata.EpisodeTitle.ToUpperInvariant())
                .Append(" <\n\n");
            builder.Append("[[episode: ").Append(metadata.EpisodeId)
                .Append(" | artifact: ").Append(metadata.Artifact)
                .Append(" | approved: true]]\n\n");
            if (profile.InsertionMarker is string marker)
            {
                builder.Append("[[insertion: ").Append(marker).Append("]]\n\n");
            }

            AppendFountainBody(builder, body);
        }

        if (profile.IncludeCredits && credits.RollingCredits)
        {
            AppendFountainRollingCredits(builder, credits);
        }

        return builder.ToString();
    }

    private static void AppendMarkdownHeader(StringBuilder builder, EpisodeExportMetadata metadata)
    {
        builder.Append("---\n");
        AppendScalar(builder, "project", metadata.ProjectId);
        AppendScalar(builder, "projectTitle", metadata.ProjectTitle);
        AppendScalar(builder, "episode", metadata.EpisodeId);
        AppendScalar(builder, "episodeTitle", metadata.EpisodeTitle);
        if (metadata.SeasonId is string seasonId)
        {
            AppendScalar(builder, "season", seasonId);
        }

        if (metadata.SeasonTitle is string seasonTitle)
        {
            AppendScalar(builder, "seasonTitle", seasonTitle);
        }

        if (metadata.EpisodePosition is int position)
        {
            AppendScalar(builder, "episodePosition", position.ToString(CultureInfo.InvariantCulture));
        }

        AppendScalar(builder, "artifact", metadata.Artifact.ToString());
        if (metadata.ContentHash is string hash)
        {
            AppendScalar(builder, "contentHash", hash);
        }

        AppendScalar(builder, "approved", "true");
        AppendScalar(builder, "profile", metadata.Profile.Name);
        AppendScalar(builder, "format", "markdown");
        AppendScalar(builder, "exportedAt", FormatTimestamp(metadata.ExportedAt));
        builder.Append("---\n");
    }

    private static void AppendFountainTitlePage(StringBuilder builder, EpisodeExportMetadata metadata)
    {
        builder.Append("Title: ").Append(EscapeTitlePage(metadata.EpisodeTitle)).Append('\n');
        builder.Append("Author: ").Append(EscapeTitlePage(metadata.ProjectTitle)).Append('\n');
        builder.Append("Draft date: ").Append(FormatTimestamp(metadata.ExportedAt)).Append('\n');
        builder.Append("Source: ").Append(EscapeTitlePage(metadata.Artifact.ToString())).Append('\n');
        if (metadata.ContentHash is string hash)
        {
            builder.Append("Content-Hash: ").Append(EscapeTitlePage(hash)).Append('\n');
        }

        builder.Append("Profile: ").Append(metadata.Profile.Name).Append('\n');
    }

    private static void AppendFountainCredits(StringBuilder builder, ProjectCredits credits)
    {
        foreach (var credit in credits.Entries)
        {
            builder.Append("Credit: ")
                .Append(EscapeTitlePage($"{credit.Role}: {credit.Name}"))
                .Append('\n');
        }

        builder.Append('\n');
    }

    private static void AppendMarkdownCredits(StringBuilder builder, ProjectCredits credits)
    {
        if (credits.IsEmpty)
        {
            return;
        }

        builder.Append("## Credits\n\n");
        foreach (var credit in credits.Entries)
        {
            builder.Append("- **").Append(credit.Role).Append("**: ")
                .Append(credit.Name).Append('\n');
        }

        builder.Append('\n');
    }

    private static void AppendMarkdownRollingCredits(StringBuilder builder, ProjectCredits credits)
    {
        if (credits.IsEmpty)
        {
            return;
        }

        builder.Append("\n---\n\n## Rolling credits\n\n");
        foreach (var credit in credits.Entries)
        {
            builder.Append("- ").Append(credit.Role).Append(": ")
                .Append(credit.Name).Append('\n');
        }
    }

    private static void AppendFountainRollingCredits(StringBuilder builder, ProjectCredits credits)
    {
        if (credits.IsEmpty)
        {
            return;
        }

        builder.Append("\n> ROLLING CREDITS <\n\n");
        foreach (var credit in credits.Entries)
        {
            builder.Append(credit.Role).Append(": ").Append(credit.Name).Append("\n\n");
        }
    }

    private static void AppendMarkdownMarker(StringBuilder builder, ExportProfile profile)
    {
        if (profile.InsertionMarker is string marker)
        {
            builder.Append("<!-- insertion: ").Append(marker).Append(" -->\n\n");
        }
    }

    private static void AppendFountainMarker(StringBuilder builder, ExportProfile profile)
    {
        if (profile.InsertionMarker is string marker)
        {
            builder.Append("[[insertion: ").Append(marker).Append("]]\n\n");
        }
    }

    private static void AppendNormalizedBody(StringBuilder builder, string body)
    {
        var normalized = body.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .TrimEnd();
        if (normalized.Length > 0)
        {
            builder.Append(normalized).Append('\n');
        }

        if (builder.Length > 0 && builder[^1] != '\n')
        {
            builder.Append('\n');
        }
    }

    private static void AppendFountainBody(StringBuilder builder, string body)
    {
        var normalized = body.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        foreach (var raw in normalized.Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith('#'))
            {
                line = line.TrimStart('#').TrimStart();
                if (IsSceneHeading(line))
                {
                    line = line.ToUpperInvariant();
                }
            }
            else if (line.StartsWith("- ", StringComparison.Ordinal)
                || line.StartsWith("* ", StringComparison.Ordinal))
            {
                line = line[2..];
            }

            builder.Append(line).Append("\n\n");
        }
    }

    private static bool IsSceneHeading(string line) =>
        line.StartsWith("INT.", StringComparison.OrdinalIgnoreCase)
        || line.StartsWith("EXT.", StringComparison.OrdinalIgnoreCase)
        || line.StartsWith("INT/EXT.", StringComparison.OrdinalIgnoreCase)
        || line.StartsWith("I/E.", StringComparison.OrdinalIgnoreCase);

    private static void AppendScalar(StringBuilder builder, string key, string value)
    {
        builder.Append(key).Append(": ").Append(JsonSerializer.Serialize(value)).Append('\n');
    }

    private static string EscapeTitlePage(string value) =>
        value.Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Trim();

    private static string FormatTimestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
