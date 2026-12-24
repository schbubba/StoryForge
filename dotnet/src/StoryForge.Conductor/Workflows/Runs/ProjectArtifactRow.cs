using System.Globalization;
using Microsoft.Data.Sqlite;
using StoryForge.Core.Artifacts;

namespace StoryForge.Conductor.Workflows.Runs;

/// <summary>Reads one project artifact row from the shared column order.</summary>
internal static class ProjectArtifactRow
{
    /// <summary>
    /// Reads the project artifact select: the artifact, its run artifact media
    /// fallback and the producer metadata appended after that.
    /// </summary>
    public static ProjectArtifactRecord Read(SqliteDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.GetInt32(2),
        reader.GetString(3),
        reader.GetString(4),
        reader.IsDBNull(5) ? null : reader.GetString(5),
        reader.IsDBNull(6) ? null : reader.GetString(6),
        reader.IsDBNull(7) ? null : reader.GetString(7),
        reader.IsDBNull(8) ? null : reader.GetInt32(8),
        DateTimeOffset.Parse(
            reader.GetString(9),
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind),
        reader.IsDBNull(10) ? "application/octet-stream" : reader.GetString(10),
        reader.IsDBNull(11) ? 0 : reader.GetInt64(11),
        reader.IsDBNull(12) ? string.Empty : reader.GetString(12),
        reader.FieldCount > 14 && !reader.IsDBNull(14)
            ? reader.GetString(14)
            : ArtifactProducerKinds.WorkflowStep,
        reader.FieldCount > 15 && !reader.IsDBNull(15) ? reader.GetString(15) : null,
        reader.FieldCount > 16 && !reader.IsDBNull(16) ? reader.GetString(16) : null);
}
