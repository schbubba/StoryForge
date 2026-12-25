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

/// <summary>One organization document family page entry with all its versions.</summary>
public sealed record OrganizationDocumentFamilyRecord(
    string ArtifactId,
    string ArtifactType,
    IReadOnlyList<OrganizationDocumentRecord> Versions);

/// <summary>Stored bytes of one organization document version.</summary>
public sealed record OrganizationDocumentContent(byte[] Bytes, string MediaType, string FileName);

/// <summary>The stored bytes of an organization document could not be read.</summary>
public sealed class OrganizationDocumentUnreadableException : Exception
{
    public OrganizationDocumentUnreadableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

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
