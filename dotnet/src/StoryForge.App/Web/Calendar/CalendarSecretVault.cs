using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace StoryForge.App.Web.Calendar;

/// <summary>
/// Runtime-only secret vault port. Calendar stores keep only a <c>vault://</c>
/// reference; token values are written at OAuth callback, resolved only at
/// dispatch time and removed on disconnect.
/// </summary>
internal interface ICalendarSecretVault
{
    Task<string> StoreAsync(
        string organizationId,
        string connectionId,
        string secret,
        CancellationToken cancellationToken);

    Task<string?> ResolveAsync(string reference, CancellationToken cancellationToken);

    Task<bool> RemoveAsync(string reference, CancellationToken cancellationToken);
}

/// <summary>
/// Process-memory vault adapter used as the default and by tests/local
/// fake-provider runs. It never persists token values, so connections do not
/// survive a process restart with this adapter. A host that enables Google
/// connections must supply a persistent encrypted adapter through
/// <see cref="CalendarGoogleOptions.Vault"/>.
/// </summary>
internal sealed partial class InMemoryCalendarSecretVault : ICalendarSecretVault
{
    private readonly ConcurrentDictionary<string, string> _values =
        new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> References => _values.Keys.ToArray();

    public Task<string> StoreAsync(
        string organizationId,
        string connectionId,
        string secret,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        var reference = BuildReference(organizationId, connectionId);
        _values[reference] = secret;
        return Task.FromResult(reference);
    }

    public Task<string?> ResolveAsync(string reference, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_values.GetValueOrDefault(reference));
    }

    public Task<bool> RemoveAsync(string reference, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_values.TryRemove(reference, out _));
    }

    public static string BuildReference(string organizationId, string connectionId)
    {
        var org = SanitizeSegment(organizationId);
        var id = SanitizeSegment(connectionId);
        return $"vault://calendar/{org}/{id}";
    }

    internal static void ValidateReference(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference)
            || !ReferencePattern().IsMatch(reference))
        {
            throw new CalendarVaultException("The calendar vault reference is invalid.");
        }
    }

    private static string SanitizeSegment(string value)
    {
        var cleaned = SegmentPattern().Replace(value.Trim().ToLowerInvariant(), "-");
        return cleaned.Length == 0 ? "entry" : cleaned[..Math.Min(64, cleaned.Length)];
    }

    [GeneratedRegex("^vault://calendar/[a-z0-9][a-z0-9-]{0,63}/[a-z0-9][a-z0-9-]{0,63}$",
        RegexOptions.CultureInvariant)]
    private static partial Regex ReferencePattern();

    [GeneratedRegex("[^a-z0-9-]+", RegexOptions.CultureInvariant)]
    private static partial Regex SegmentPattern();
}

internal sealed class CalendarVaultException(string message) : Exception(message);

/// <summary>Deterministic vault for tests that can fail or inspect cleanup.</summary>
internal sealed class FakeCalendarSecretVault : ICalendarSecretVault
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public bool FailStore { get; set; }

    public bool FailRemove { get; set; }

    public int StoreCalls { get; private set; }

    public int RemoveCalls { get; private set; }

    public int ResolveCalls { get; private set; }

    public IReadOnlyList<string> References
    {
        get
        {
            lock (_gate)
            {
                return _values.Keys.ToArray();
            }
        }
    }

    public Task<string> StoreAsync(
        string organizationId,
        string connectionId,
        string secret,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            StoreCalls++;
            if (FailStore)
            {
                throw new CalendarVaultException("The credential vault is not available.");
            }

            var reference = InMemoryCalendarSecretVault.BuildReference(
                organizationId,
                connectionId);
            _values[reference] = secret;
            return Task.FromResult(reference);
        }
    }

    public Task<string?> ResolveAsync(string reference, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            ResolveCalls++;
            return Task.FromResult(_values.GetValueOrDefault(reference));
        }
    }

    public Task<bool> RemoveAsync(string reference, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            RemoveCalls++;
            if (FailRemove)
            {
                throw new CalendarVaultException("The credential vault is not available.");
            }

            return Task.FromResult(_values.Remove(reference));
        }
    }
}

internal sealed record CalendarOAuthSecret(
    string AccessToken,
    string? RefreshToken,
    DateTimeOffset? ExpiresAt);
