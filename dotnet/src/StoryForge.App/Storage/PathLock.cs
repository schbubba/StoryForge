using System.Diagnostics;

namespace StoryForge.App.Storage;

/// <summary>
/// An exclusive OS-level lock on a file, shared by every StoryForge process
/// that touches the data beside it. The in-process gates serialise threads;
/// this closes the gap when a batch runner and a CLI, or two batch runs, touch
/// the same report or review set at once.
/// </summary>
public sealed class PathLock : IDisposable, IAsyncDisposable
{
    /// <summary>File name a store uses for its directory's lock.</summary>
    public const string DefaultFileName = ".lock";

    /// <summary>How long a store waits for a peer process before failing.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    private readonly FileStream _stream;

    private PathLock(FileStream stream) => _stream = stream;

    /// <summary>Locks <c>.lock</c> inside <paramref name="directory"/>.</summary>
    public static Task<PathLock> AcquireDirectoryAsync(
        string directory,
        TimeSpan timeout,
        CancellationToken cancellationToken = default) =>
        AcquireAsync(
            Path.Combine(directory, DefaultFileName), timeout, cancellationToken);

    /// <summary>
    /// Opens <paramref name="path"/> with <see cref="FileShare.None"/>, waiting
    /// up to <paramref name="timeout"/> for another holder to release it.
    /// </summary>
    /// <exception cref="TimeoutException">
    /// Another process held the lock for the whole timeout, so the caller can
    /// report a clear failure instead of losing an update.
    /// </exception>
    public static async Task<PathLock> AcquireAsync(
        string path,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }

        path = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            System.IO.Directory.CreateDirectory(directory);
        }

        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (TryOpen(path, out var stream))
            {
                return new PathLock(stream);
            }

            var remaining = timeout - elapsed.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                break;
            }

            await Task
                .Delay(
                    remaining < TimeSpan.FromMilliseconds(25)
                        ? remaining
                        : TimeSpan.FromMilliseconds(25),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (TryOpen(path, out var last))
        {
            // A holder that released at the deadline should still win.
            return new PathLock(last);
        }

        throw new TimeoutException(
            $"Timed out after {timeout.TotalSeconds:0.#}s waiting for the lock '{path}'.");
    }

    public void Dispose() => _stream.Dispose();

    public ValueTask DisposeAsync() => _stream.DisposeAsync();

    private static bool TryOpen(string path, out FileStream stream)
    {
        try
        {
            stream = Open(path);
            return true;
        }
        catch (IOException)
        {
            // Held by someone else; the caller decides whether to wait again.
            stream = null!;
            return false;
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new IOException($"Cannot open the lock file '{path}'.", exception);
        }
    }

    private static FileStream Open(string path) => new(
        path,
        FileMode.OpenOrCreate,
        FileAccess.ReadWrite,
        FileShare.None,
        bufferSize: 1,
        FileOptions.Asynchronous);
}
