using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.Reporting;

namespace StoryForge.App;

/// <summary>
/// Operator commands for Reporting data that are deliberately manual. Snapshot
/// cleanup is never scheduled by the host; operators run it with their normal
/// maintenance window and documented backup/restore procedure.
/// </summary>
internal static class ReportingCommand
{
    private const string Usage =
        "Usage: StoryForge.App reporting cleanup-snapshots --data <dir> [--json]";

    public static async Task<int> RunAsync(
        string[] args,
        TextWriter output,
        TextWriter error)
    {
        if (args.Length == 0 || args[0] != "cleanup-snapshots")
        {
            await error.WriteLineAsync(Usage).ConfigureAwait(false);
            return 2;
        }

        string? dataDirectory = null;
        var json = false;
        for (var index = 1; index < args.Length; index++)
        {
            if (args[index] == "--data"
                && index + 1 < args.Length
                && dataDirectory is null)
            {
                dataDirectory = args[++index];
            }
            else if (args[index] == "--json" && !json)
            {
                json = true;
            }
            else
            {
                await error.WriteLineAsync(Usage).ConfigureAwait(false);
                return 2;
            }
        }

        if (string.IsNullOrWhiteSpace(dataDirectory))
        {
            await error.WriteLineAsync(Usage).ConfigureAwait(false);
            return 2;
        }

        try
        {
            var path = Path.Combine(dataDirectory, "reporting.db");
            var expired = 0;
            if (File.Exists(path))
            {
                var store = new ReportingStore(path);
                expired = store
                    .CleanupExpiredSnapshots(DateTimeOffset.UtcNow)
                    .ExpiredSnapshots;
            }

            if (json)
            {
                await output.WriteLineAsync(
                        JsonSerializer.Serialize(new { expiredSnapshots = expired }))
                    .ConfigureAwait(false);
            }
            else
            {
                await output.WriteLineAsync(
                        $"Expired snapshots cleaned: {expired}.")
                    .ConfigureAwait(false);
            }

            return 0;
        }
        catch (Exception exception) when (exception is SqliteException
            or IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or ReportingException)
        {
            await error.WriteLineAsync("Cannot run 'reporting': cleanup failed.")
                .ConfigureAwait(false);
            return 3;
        }
    }
}
