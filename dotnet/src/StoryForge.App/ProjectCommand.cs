using System.Globalization;
using StoryForge.App.Storage.Projects;

namespace StoryForge.App;

/// <summary>
/// Project lifecycle commands. This slice creates, opens, lists and shows project
/// databases and validates legacy drafts; it does not import them.
/// </summary>
public sealed class ProjectCommand
{
    private readonly SqliteProjectStore _store;
    private readonly LegacyDraftImportPlanner _planner;

    public ProjectCommand(SqliteProjectStore store, LegacyDraftImportPlanner planner)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(planner);

        _store = store;
        _planner = planner;
    }

    /// <summary>Creates a project and initializes schema v1.</summary>
    public async Task<int> CreateAsync(
        string id,
        string title,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);

        var stored = await _store.CreateAsync(id, title, cancellationToken).ConfigureAwait(false);
        await WriteSummaryAsync(stored, output).ConfigureAwait(false);
        return 0;
    }

    /// <summary>Opens an existing project and prints its stored identity.</summary>
    public async Task<int> OpenAsync(
        string id,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);

        var stored = await _store.OpenAsync(id, cancellationToken).ConfigureAwait(false);
        await WriteSummaryAsync(stored, output).ConfigureAwait(false);
        return 0;
    }

    /// <summary>Reads every project in the workspace without changing it.</summary>
    public async Task<int> ListAsync(
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);

        var projects = await _store.ListAsync(cancellationToken).ConfigureAwait(false);
        await output.WriteLineAsync($"projects: {_store.Directory}").ConfigureAwait(false);
        await output.WriteLineAsync(
                $"count: {projects.Count.ToString(CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);
        await output.WriteLineAsync("id\ttitle\tcreated\tpath").ConfigureAwait(false);

        foreach (var stored in projects)
        {
            await output.WriteLineAsync(
                    $"{stored.Project.Id}\t{stored.Project.Title}\t"
                    + $"{stored.Project.CreatedAt.ToString("O", CultureInfo.InvariantCulture)}\t"
                    + stored.Directory)
                .ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>Reads one project without changing its database.</summary>
    public async Task<int> ShowAsync(
        string id,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);

        var stored = await _store.OpenReadOnlyAsync(id, cancellationToken).ConfigureAwait(false);
        await WriteSummaryAsync(stored, output).ConfigureAwait(false);
        return 0;
    }

    /// <summary>
    /// Scans legacy drafts and prints what a future import would accept. It
    /// returns 3 when any record is skipped or conflicting.
    /// </summary>
    public async Task<int> ImportAsync(
        string id,
        string draftsDirectory,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);

        var stored = await _store
            .OpenReadOnlyAsync(id, cancellationToken)
            .ConfigureAwait(false);
        var plan = await _planner
            .PlanAsync(draftsDirectory, cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync($"project: {stored.Project.Id}").ConfigureAwait(false);
        await output.WriteLineAsync($"drafts: {Path.GetFullPath(draftsDirectory)}").ConfigureAwait(false);
        await output.WriteLineAsync(
                $"scanned: {plan.Scanned.ToString(CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"importable: {plan.Importable.Count.ToString(CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"skipped: {plan.Skipped.Count.ToString(CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"conflicts: {plan.Conflicts.Count.ToString(CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);

        foreach (var candidate in plan.Importable)
        {
            await output.WriteLineAsync(
                    $"import {candidate.RecordPath} id={candidate.RecordId} hash={candidate.TextHash}")
                .ConfigureAwait(false);
        }

        foreach (var skip in plan.Skipped)
        {
            await output.WriteLineAsync($"skip {skip.RecordPath}: {skip.Reason}")
                .ConfigureAwait(false);
        }

        foreach (var conflict in plan.Conflicts)
        {
            await output.WriteLineAsync($"conflict {conflict.RecordPath}: {conflict.Reason}")
                .ConfigureAwait(false);
        }

        return plan.Skipped.Count == 0 && plan.Conflicts.Count == 0 ? 0 : 3;
    }

    private static async Task WriteSummaryAsync(StoredProject stored, TextWriter output)
    {
        await output.WriteLineAsync($"project: {stored.Project.Id}").ConfigureAwait(false);
        await output.WriteLineAsync($"title: {stored.Project.Title}").ConfigureAwait(false);
        await output.WriteLineAsync(
                $"created: {stored.Project.CreatedAt.ToString("O", CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);
        await output.WriteLineAsync($"path: {stored.Directory}").ConfigureAwait(false);
        await output.WriteLineAsync($"database: {stored.DatabasePath}").ConfigureAwait(false);
        await output.WriteLineAsync(
                $"schema: {stored.SchemaVersion.ToString(CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);
    }
}
