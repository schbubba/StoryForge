using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using StoryForge.App.Storage.Projects;
using StoryForge.ShortDrama.Projects;

namespace StoryForge.App;

/// <summary>
/// The result of checking a stored project without writing to it or contacting
/// the inference service.
/// </summary>
public sealed record ProjectValidationResult(
    string ProjectId,
    int? SchemaVersion,
    int Series,
    int Seasons,
    int Episodes,
    int Characters,
    int Locations,
    int CanonFacts,
    IReadOnlyList<ProjectValidationIssue> Issues)
{
    /// <summary>Whether every readable part of the project passed its checks.</summary>
    public bool IsValid => Issues.Count == 0;
}

/// <summary>
/// Validates a stored project offline. The database is opened read-only, so a
/// project behind the current schema is reported instead of migrated, and every
/// row is checked independently so one broken field does not hide the others.
/// </summary>
public sealed class ProjectValidator
{
    private readonly SqliteProjectStore _store;

    public ProjectValidator(SqliteProjectStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
    }

    public async Task<ProjectValidationResult> ValidateAsync(
        string projectId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);

        var id = projectId.Trim();
        var issues = new List<ProjectValidationIssue>();

        StoredProject stored;
        try
        {
            stored = await _store.OpenReadOnlyAsync(id, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsUnusable(exception))
        {
            return await OpenFailure(id, exception, issues, cancellationToken)
                .ConfigureAwait(false);
        }

        if (!string.Equals(stored.Project.Id, id, StringComparison.Ordinal))
        {
            issues.Add(new ProjectValidationIssue(
                "project.db/projects/id",
                $"contains project '{stored.Project.Id}' but the directory is '{id}'."));
        }

        if (stored.SchemaVersion != ProjectDatabase.CurrentSchemaVersion)
        {
            issues.Add(new ProjectValidationIssue(
                "project.db/schema",
                $"uses schema {stored.SchemaVersion}, but this build supports "
                + $"{ProjectDatabase.CurrentSchemaVersion}; open the project for "
                + "writing to migrate."));
            return Empty(stored.Project.Id, stored.SchemaVersion, issues);
        }

        ProjectValidationSnapshot snapshot;
        try
        {
            var database = new ProjectDatabase(stored.Directory);
            await using var connection = await database
                .OpenAsync(create: false, readOnly: true, cancellationToken)
                .ConfigureAwait(false);
            snapshot = await database
                .ReadForValidationAsync(connection, stored.Project, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (IsUnusable(exception))
        {
            issues.Add(new ProjectValidationIssue("project.db", Clean(exception.Message)));
            return Empty(stored.Project.Id, stored.SchemaVersion, issues);
        }

        issues.AddRange(snapshot.Issues);
        return new ProjectValidationResult(
            stored.Project.Id,
            stored.SchemaVersion,
            snapshot.Series.Count,
            snapshot.Seasons.Count,
            snapshot.Episodes.Count,
            snapshot.Characters.Count,
            snapshot.Locations.Count,
            snapshot.CanonFacts.Count,
            issues);
    }

    private async Task<ProjectValidationResult> OpenFailure(
        string id,
        Exception exception,
        List<ProjectValidationIssue> issues,
        CancellationToken cancellationToken)
    {
        var schemaVersion = await TryReadSchemaVersionAsync(id, cancellationToken)
            .ConfigureAwait(false);
        if (schemaVersion is int version
            && version != ProjectDatabase.CurrentSchemaVersion
            && version > 0)
        {
            issues.Add(new ProjectValidationIssue(
                "project.db/schema",
                $"uses schema {version}, but this build supports "
                + $"{ProjectDatabase.CurrentSchemaVersion}."));
            return Empty(id, version, issues);
        }

        issues.Add(new ProjectValidationIssue("project.db", Clean(exception.Message)));
        return Empty(id, schemaVersion, issues);
    }

    private async Task<int?> TryReadSchemaVersionAsync(
        string id,
        CancellationToken cancellationToken)
    {
        try
        {
            var database = new ProjectDatabase(
                Path.Combine(_store.Directory, Project.ValidateId(id)));
            if (!File.Exists(database.DatabasePath))
            {
                return null;
            }

            await using var connection = new SqliteConnection(
                $"Data Source={database.DatabasePath};Mode=ReadOnly;Pooling=False");
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version;";
            var value = await command
                .ExecuteScalarAsync(cancellationToken)
                .ConfigureAwait(false);
            return Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception exception) when (
            IsUnusable(exception) || exception is InvalidOperationException)
        {
            return null;
        }
    }

    private static bool IsUnusable(Exception exception) =>
        exception is ArgumentException or IOException or UnauthorizedAccessException
            or InvalidDataException or FormatException or OverflowException
            or InvalidCastException or System.Text.Json.JsonException or SqliteException;

    private static string Clean(string message)
    {
        message = Regex.Replace(
            message,
            "^Project database '[^']*' ",
            string.Empty);
        var parameter = message.IndexOf("(Parameter", StringComparison.Ordinal);
        if (parameter >= 0)
        {
            message = message[..parameter];
        }

        return message.ReplaceLineEndings(" ").Trim();
    }

    private static ProjectValidationResult Empty(
        string projectId,
        int? schemaVersion,
        IReadOnlyList<ProjectValidationIssue> issues) =>
        new(projectId, schemaVersion, 0, 0, 0, 0, 0, 0, issues);
}
