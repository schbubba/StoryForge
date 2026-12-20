using Microsoft.Extensions.Logging;
using StoryForge.Core.Organizations;

namespace StoryForge.App.Web.Workflows;

/// <summary>
/// Moves unowned legacy workflow-builder drafts into the local organization's
/// draft directory. Per-file moves make a crash or repeated start safe.
/// </summary>
internal static class WorkflowDraftMigration
{
    public static void MigrateLegacyDrafts(string dataDirectory, ILogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        var dataRoot = Path.GetFullPath(dataDirectory);
        var legacyDirectory = WorkflowStorageLayout.LegacyDraftsDirectory(dataRoot);
        if (!Directory.Exists(legacyDirectory))
        {
            return;
        }

        string[] entries;
        try
        {
            entries = Directory.EnumerateFileSystemEntries(legacyDirectory)
                .OrderBy(entry => entry, StringComparer.Ordinal)
                .ToArray();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            logger?.LogWarning(
                exception,
                "The legacy workflow draft directory could not be read; migration was skipped.");
            return;
        }

        var targetDirectory = WorkflowStorageLayout.OrganizationDraftsDirectory(
            dataRoot,
            OrganizationIds.LocalOrganization);
        var moved = 0;
        foreach (var entry in entries)
        {
            var fileName = Path.GetFileName(entry);
            if (Directory.Exists(entry)
                || !string.Equals(Path.GetExtension(fileName), ".json", StringComparison.Ordinal))
            {
                logger?.LogWarning(
                    "Legacy workflow draft entry '{Name}' was left in place because it is not a valid draft file.",
                    fileName);
                continue;
            }

            var draftId = Path.GetFileNameWithoutExtension(fileName);
            if (!WorkflowStorageLayout.IsValidDraftId(draftId))
            {
                logger?.LogWarning(
                    "Legacy workflow draft '{File}' was left in place because its name is not a valid draft id.",
                    fileName);
                continue;
            }

            var target = Path.Combine(targetDirectory, draftId + ".json");
            if (File.Exists(target))
            {
                logger?.LogWarning(
                    "Legacy workflow draft '{DraftId}' was left in place because the local organization already has a draft with that id.",
                    draftId);
                continue;
            }

            try
            {
                Directory.CreateDirectory(targetDirectory);
                File.Move(entry, target, overwrite: false);
                moved++;
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                logger?.LogWarning(
                    exception,
                    "Legacy workflow draft '{DraftId}' could not be moved and was left in place.",
                    draftId);
            }
        }

        try
        {
            if (!Directory.EnumerateFileSystemEntries(legacyDirectory).Any())
            {
                Directory.Delete(legacyDirectory, recursive: false);
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            logger?.LogWarning(
                exception,
                "The empty legacy workflow draft directory could not be removed.");
        }

        if (moved > 0)
        {
            logger?.LogInformation(
                "Moved {Count} legacy workflow draft(s) to the local organization.",
                moved);
        }
    }
}
