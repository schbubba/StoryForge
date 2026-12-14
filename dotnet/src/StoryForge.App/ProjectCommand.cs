using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows.Runs;

namespace StoryForge.App;

/// <summary>Backs up and restores one project directory and its rows.</summary>
public sealed class ProjectCommand
{
    /// <summary>The command line of <c>project</c>.</summary>
    public static readonly string Help =
        "Use 'project backup <projectId> --to <archive>' or "
        + "'project restore <archive> [--force]'. Both accept [--data <dir>].";

    /// <summary>Reads the command line after the <c>project</c> word.</summary>
    public static ProjectCommandOptions Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Count == 0)
        {
            throw new ArgumentException(Help);
        }

        var action = args[0];
        if (action is not ("backup" or "restore"))
        {
            throw new ArgumentException(
                $"Unknown project action '{action}'. {Help}");
        }

        string? projectId = null;
        string? archive = null;
        var data = "data";
        var force = false;
        for (var index = 1; index < args.Count; index++)
        {
            var argument = args[index];
            var value = index + 1 < args.Count ? args[index + 1] : null;
            switch (argument)
            {
                case "--to" when action == "backup":
                    archive = RequireValue(argument, value);
                    index++;
                    break;
                case "--data":
                    data = RequireValue(argument, value);
                    index++;
                    break;
                case "--force" when action == "restore":
                    force = true;
                    break;
                default:
                    if (argument.StartsWith("--", StringComparison.Ordinal))
                    {
                        throw new ArgumentException(
                            $"Unknown project option '{argument}'. {Help}");
                    }

                    if (action == "backup" && projectId is null)
                    {
                        projectId = argument;
                    }
                    else if (action == "restore" && archive is null)
                    {
                        archive = argument;
                    }
                    else
                    {
                        throw new ArgumentException(
                            $"Unexpected project argument '{argument}'. {Help}");
                    }

                    break;
            }
        }

        if (action == "backup" && string.IsNullOrWhiteSpace(projectId))
        {
            throw new ArgumentException("project backup needs a project id.");
        }

        if (string.IsNullOrWhiteSpace(archive))
        {
            throw new ArgumentException(
                action == "backup"
                    ? "project backup needs --to <archive>."
                    : "project restore needs an archive path.");
        }

        return new ProjectCommandOptions(action, projectId, archive, data, force);
    }

    /// <summary>Runs one backup or restore.</summary>
    public async Task<int> ExecuteAsync(
        ProjectCommandOptions options,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        cancellationToken.ThrowIfCancellationRequested();
        var database = Path.Combine(options.DataDirectory, "runs.db");

        try
        {
            // Create the current schema before a restore writes rows into it.
            var store = new WorkflowRunStore(database);
            _ = new ProjectStore(database);
            if (options.Action == "backup")
            {
                var archive = ProjectBackup.Create(
                    store.DatabasePath,
                    options.ProjectId!,
                    options.ArchivePath);
                await output
                    .WriteLineAsync(
                        $"project {options.ProjectId} backed up to {archive}")
                    .ConfigureAwait(false);
                return 0;
            }

            var projectId = ProjectBackup.Restore(
                store.DatabasePath,
                options.ArchivePath,
                options.Force);
            await output
                .WriteLineAsync($"project {projectId} restored from {options.ArchivePath}")
                .ConfigureAwait(false);
            return 0;
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or KeyNotFoundException
            or JsonException
            or SqliteException)
        {
            await error.WriteLineAsync($"Cannot run 'project': {exception.Message}")
                .ConfigureAwait(false);
            return 3;
        }
    }

    private static string RequireValue(string argument, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"{argument} requires a value.");
        }

        return value;
    }
}

/// <summary>One parsed <c>project</c> command.</summary>
public sealed record ProjectCommandOptions(
    string Action,
    string? ProjectId,
    string ArchivePath,
    string DataDirectory,
    bool Force);
