namespace CronusFlow.Conductor.Workflows.Runs;

/// <summary>
/// Host content boundary for artifact, document, report and export files. A
/// hosted implementation writes tenant-bound object storage references; the
/// default self-hosted path keeps local files under the data directory.
/// </summary>
public interface IArtifactContentBackend
{
    void Put(
        string organizationId,
        string relativeKey,
        byte[] bytes,
        string contentType);

    byte[]? Get(string organizationId, string relativeKey);

    bool Delete(string organizationId, string relativeKey);
}

/// <summary>Opaque stored reference for one hosted artifact content object.</summary>
public static class HostedArtifactReference
{
    public const string Prefix = "hosted-object:";

    private static readonly string[] AllowedRoots =
        ["artifacts", "projects", "organizations", "exports"];

    public static string Format(string relativeKey) =>
        Prefix + RequireRelativeKey(relativeKey);

    public static bool TryParse(string? value, out string relativeKey)
    {
        relativeKey = string.Empty;
        if (string.IsNullOrWhiteSpace(value)
            || !value.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var candidate = value[Prefix.Length..];
        if (!IsSafeRelativeKey(candidate))
        {
            return false;
        }

        relativeKey = candidate;
        return true;
    }

    public static string RequireRelativeKey(string relativeKey)
    {
        if (string.IsNullOrWhiteSpace(relativeKey)
            || !IsSafeRelativeKey(relativeKey))
        {
            throw new ArgumentException(
                "The hosted artifact relative key is not safe.",
                nameof(relativeKey));
        }

        return relativeKey;
    }

    private static bool IsSafeRelativeKey(string value)
    {
        if (value.Length is 0 or > 512
            || value.Any(char.IsControl)
            || value.StartsWith('/')
            || value.Contains('\\', StringComparison.Ordinal)
            || value.Contains(':', StringComparison.Ordinal)
            || value.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        var parts = value.Split('/');
        if (parts.Length < 2 || !AllowedRoots.Contains(parts[0], StringComparer.Ordinal))
        {
            return false;
        }

        return parts.All(part =>
            part.Length > 0
            && part is not "." and not ".."
            && part.All(character =>
                char.IsAsciiLetterOrDigit(character)
                || character is '_' or '-' or '.'));
    }
}
