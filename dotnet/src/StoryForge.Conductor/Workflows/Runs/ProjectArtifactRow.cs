using System.Globalization;
using Microsoft.Data.Sqlite;
using StoryForge.Core.Artifacts;

namespace StoryForge.Conductor.Workflows.Runs;

/// <summary>Reads one project artifact row from the shared column order.</summary>
internal static class ProjectArtifactRow
{
    /// <summary>
    /// Reads columns 0 to 13 of the project artifact select: the artifact
    /// followed by its run artifact media type, length and path.
    /// </summary>
    public static ProjectArtifactRecord Read(SqliteDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.GetInt32(2),
        reader.GetString(3),
        reader.GetString(4),
        reader.IsDBNull(5) ? null : reader.GetString(5),
        reader.IsDBNull(6) ? null : reader.GetString(6),
        reader.GetString(7),
        reader.GetString(8),
        reader.GetInt32(9),
        DateTimeOffset.Parse(
            reader.GetString(10),
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind),
        reader.IsDBNull(11) ? "application/octet-stream" : reader.GetString(11),
        reader.IsDBNull(12) ? 0 : reader.GetInt64(12),
        reader.IsDBNull(13) ? string.Empty : reader.GetString(13));
}
