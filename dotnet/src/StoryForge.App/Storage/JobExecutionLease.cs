namespace StoryForge.App.Storage;

/// <summary>
/// Exclusive right to execute one job. Dispose it to let another process run the
/// job; the lock is an operating-system file lock, so it is released even when
/// the owning process dies.
/// </summary>
public sealed class JobExecutionLease : IDisposable
{
    private readonly FileStream _stream;
    private bool _disposed;

    internal JobExecutionLease(string jobId, FileStream stream)
    {
        JobId = jobId;
        _stream = stream;
    }

    public string JobId { get; }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stream.Dispose();
    }
}

/// <summary>Another process already holds this job's execution lease.</summary>
public sealed class JobAlreadyRunningException : IOException
{
    public JobAlreadyRunningException(string jobId, Exception? innerException = null)
        : base($"Job '{jobId}' is already running in another process.", innerException)
    {
        JobId = jobId;
    }

    public string JobId { get; }
}
