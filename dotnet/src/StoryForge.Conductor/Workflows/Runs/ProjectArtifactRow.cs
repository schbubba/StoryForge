using System.Globalization;
using Microsoft.Data.Sqlite;
using StoryForge.Core.Artifacts;

namespace StoryForge.Conductor.Workflows.Runs;

/// <summary>Reads one project artifact row from the shared column order.</summary>
internal static class ProjectArtifactRow
{
    /// <summary>
    /// Reads columns 0 to 12 of the project artifact select: the artifact
    /// followed by its run artifact media type, length and path.
    /// </summary>
    public static ProjectArtifactRecord Read(SqliteDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.GetInt32(2),
        reader.GetString(3),
        reader.GetString(4),
        reader.IsDBNull(5) ? null : reader.GetString(5),
        reader.GetString(6),
        reader.GetString(7),
        reader.GetInt32(8),
        DateTimeOffset.Parse(
            reader.GetString(9),
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind),
        reader.IsDBNull(10) ? "application/octet-stream" : reader.GetString(10),
        reader.IsDBNull(11) ? 0 : reader.GetInt64(11),
        reader.IsDBNull(12) ? string.Empty : reader.GetString(12));
}
