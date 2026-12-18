using Microsoft.Data.Sqlite;

namespace StoryForge.App.Audit;

/// <summary>
/// The audit service boundary. Application producers use this write-only path;
/// the store and its database connection stay behind it.
/// </summary>
internal sealed class AuditService
{
    public const string HostProducer = "storyforge-host";

    private readonly AuditStore _store;

    public AuditService(AuditStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
    }

    public string DatabasePath => _store.DatabasePath;

    public AuditEventRecord Record(AuditEventSubmission submission, out bool duplicate) =>
        Record(submission, HostProducer, out duplicate);

    public AuditEventRecord Record(
        AuditEventSubmission submission,
        string producerService,
        out bool duplicate)
    {
        try
        {
            return _store.Append(submission, producerService, out duplicate);
        }
        catch (Exception exception) when (
            exception is SqliteException or IOException or UnauthorizedAccessException)
        {
            throw new AuditUnavailableException(
                "The audit store is not available.",
                exception);
        }
    }

    public void EnsureAvailable()
    {
        if (!_store.IsAvailable())
        {
            throw new AuditUnavailableException("The audit store is not available.");
        }
    }

    public void Validate(AuditEventSubmission submission, string producerService)
    {
        EnsureAvailable();
        _store.Validate(submission, producerService);
    }

    public AuditEventRecord? Get(string eventId) => Wrap(() => _store.Get(eventId));

    public AuditQueryResponse Query(AuditQuery query) => Wrap(() => _store.Query(query));

    public IReadOnlyList<AuditEventRecord> Export(AuditQuery query, int maxRows = 10000) =>
        Wrap(() => _store.Export(query, maxRows));

    public AuditIntegrityReport VerifyIntegrity() => Wrap(() => _store.VerifyIntegrity());

    public AuditRetentionResult PurgeBefore(
        DateTimeOffset cutoff,
        string actorName) =>
        PurgeBefore(cutoff, actorName, HostProducer);

    public AuditRetentionResult PurgeBefore(
        DateTimeOffset cutoff,
        string actorName,
        string producerService)
    {
        try
        {
            return _store.PurgeBefore(cutoff, actorName, producerService);
        }
        catch (Exception exception) when (
            exception is SqliteException or IOException or UnauthorizedAccessException)
        {
            throw new AuditUnavailableException(
                "The audit store is not available.",
                exception);
        }
    }

    public void BackupTo(string path) => _store.BackupTo(path);

    private static T Wrap<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (Exception exception) when (
            exception is SqliteException or IOException or UnauthorizedAccessException)
        {
            throw new AuditUnavailableException(
                "The audit store is not available.",
                exception);
        }
    }
}
