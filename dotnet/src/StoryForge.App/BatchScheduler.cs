namespace StoryForge.App;

/// <summary>The outcome of one scheduled batch item.</summary>
public sealed record BatchResult<T>(T Item, bool Succeeded, string? Error)
{
    public static BatchResult<T> Success(T item) => new(item, true, null);

    public static BatchResult<T> Failed(T item, string error) => new(item, false, error);
}

/// <summary>
/// Runs independent work items with bounded concurrency. One item failing is
/// recorded and cannot stop or cancel the others; only a caller cancellation
/// stops the batch.
/// </summary>
public sealed class BatchScheduler
{
    public async Task<IReadOnlyList<BatchResult<T>>> RunAsync<T>(
        IReadOnlyList<T> items,
        int maxConcurrency,
        Func<T, CancellationToken, Task> work,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(work);
        if (maxConcurrency < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxConcurrency), maxConcurrency, "Concurrency must be at least one.");
        }

        var results = new BatchResult<T>[items.Count];
        using var gate = new SemaphoreSlim(maxConcurrency, maxConcurrency);
        var tasks = new Task[items.Count];
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            var slot = index;
            tasks[slot] = RunOneAsync(item, slot, gate, results, work, cancellationToken);
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
        return results;
    }

    private static async Task RunOneAsync<T>(
        T item,
        int slot,
        SemaphoreSlim gate,
        BatchResult<T>[] results,
        Func<T, CancellationToken, Task> work,
        CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await work(item, cancellationToken).ConfigureAwait(false);
            results[slot] = BatchResult<T>.Success(item);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            results[slot] = BatchResult<T>.Failed(
                item,
                $"{exception.GetType().Name}: {exception.Message}");
        }
        finally
        {
            gate.Release();
        }
    }
}
