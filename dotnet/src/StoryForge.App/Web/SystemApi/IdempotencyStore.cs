using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace StoryForge.App.Web.SystemApi;

/// <summary>One stored response for an Idempotency-Key.</summary>
internal sealed record IdempotentResponse(
    string Fingerprint,
    int StatusCode,
    string? ContentType,
    string? Location,
    byte[] Body,
    DateTimeOffset CreatedAt,
    string? ETag = null);

/// <summary>
/// Keeps the result of a state-changing request for 24 hours, so a retry with
/// the same Idempotency-Key returns the first result instead of doing the work
/// twice. The store is in memory: a restart forgets the keys.
/// </summary>
internal sealed class IdempotencyStore
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

    private readonly ConcurrentDictionary<string, IdempotentResponse> _entries =
        new(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, (SemaphoreSlim Gate, DateTimeOffset CreatedAt)> _gates =
        new(StringComparer.Ordinal);

    private readonly TimeProvider _time;

    public IdempotencyStore(TimeProvider? time = null) =>
        _time = time ?? TimeProvider.System;

    /// <summary>Identifies the request a key was first used for.</summary>
    public static string Fingerprint(string method, string path, byte[] body) =>
        $"{method} {path} {Convert.ToHexString(SHA256.HashData(body))}";

    /// <summary>
    /// Holds one key until the caller releases it, so two parallel retries do
    /// the work once. The second caller waits, then replays the stored result.
    /// </summary>
    public async Task<IDisposable> LockAsync(
        string key,
        CancellationToken cancellationToken)
    {
        Purge();
        var entry = _gates.GetOrAdd(
            key,
            _ => (new SemaphoreSlim(1, 1), _time.GetUtcNow()));
        await entry.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Gate(entry.Gate);
    }

    /// <summary>Finds a live entry for the key.</summary>
    public bool TryGet(string key, out IdempotentResponse response)
    {
        if (_entries.TryGetValue(key, out var entry))
        {
            if (entry.CreatedAt + Lifetime > _time.GetUtcNow())
            {
                response = entry;
                return true;
            }

            _entries.TryRemove(key, out _);
        }

        response = null!;
        return false;
    }

    /// <summary>Stores one final response for the key.</summary>
    public void Store(
        string key,
        string fingerprint,
        int statusCode,
        string? contentType,
        string? location,
        byte[] body,
        string? etag = null)
    {
        Purge();
        _entries[key] = new IdempotentResponse(
            fingerprint,
            statusCode,
            contentType,
            location,
            body,
            _time.GetUtcNow(),
            etag);
    }

    private void Purge()
    {
        var cutoff = _time.GetUtcNow() - Lifetime;
        foreach (var pair in _entries)
        {
            if (pair.Value.CreatedAt < cutoff)
            {
                _entries.TryRemove(pair.Key, out _);
            }
        }

        // A gate is only needed while a caller holds it. Drop an idle one after
        // the same lifetime, so a client cannot grow the map without bound.
        foreach (var pair in _gates)
        {
            if (pair.Value.CreatedAt < cutoff && pair.Value.Gate.CurrentCount == 1)
            {
                _gates.TryRemove(pair.Key, out _);
            }
        }
    }

    private sealed class Gate(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
}
