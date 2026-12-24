using System.Globalization;
using Microsoft.Data.Sqlite;

namespace StoryForge.Conductor.Workflows.Runs;

/// <summary>
/// One organization-owned document version. It lives in the shared artifact
/// table, but has no project owner and no workflow run or step origin.
/// </summary>
public sealed record OrganizationDocumentRecord(
    string OrganizationId,
    string ArtifactId,
    int Version,
    string ArtifactType,
    string Status,
    string? ContentHash,
    string ProducerKind,
    string? ReportGenerationId,
    string MediaType,
    long ByteLength,
    string RelativePath,
    string? FileName,
    DateTimeOffset CreatedAt);

internal static class OrganizationDocumentRow
{
    public static OrganizationDocumentRecord Read(SqliteDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.GetInt32(2),
        reader.GetString(3),
        reader.GetString(4),
        reader.IsDBNull(5) ? null : reader.GetString(5),
        reader.GetString(6),
        reader.IsDBNull(7) ? null : reader.GetString(7),
        reader.GetString(8),
        reader.GetInt64(9),
        reader.GetString(10),
        reader.IsDBNull(11) ? null : reader.GetString(11),
        DateTimeOffset.Parse(
            reader.GetString(12),
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind));
}
