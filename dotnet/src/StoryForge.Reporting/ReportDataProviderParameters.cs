using System.Globalization;
using StoryForge.Core.Artifacts;

namespace StoryForge.Reporting;

/// <summary>
/// Stable, safe parameter validation helpers for host data providers. Failures
/// never echo parameter values or source data.
/// </summary>
public static class ReportDataProviderParameters
{
    public static void RejectUnknown(
        ReportProviderRequest request,
        params string[] allowedKeys)
    {
        ArgumentNullException.ThrowIfNull(request);
        var allowed = new HashSet<string>(allowedKeys, StringComparer.Ordinal);
        foreach (var key in request.SafeParameters.Keys)
        {
            if (!allowed.Contains(key))
            {
                throw Invalid();
            }
        }
    }

    public static string? OptionalText(
        ReportProviderRequest request,
        string key,
        int maxLength = 500)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.SafeParameters.TryGetValue(key, out var value) || value is null)
        {
            return null;
        }

        if (value.Length > maxLength || ContainsControlCharacters(value))
        {
            throw Invalid();
        }

        var trimmed = value.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    public static string RequireText(
        ReportProviderRequest request,
        string key,
        int maxLength = 500)
    {
        var value = OptionalText(request, key, maxLength);
        if (value is null)
        {
            throw Invalid();
        }

        return value;
    }

    public static string RequireIdentifier(ReportProviderRequest request, string key)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.SafeParameters.TryGetValue(key, out var value)
            || value is null
            || !ReportingIdentifiers.IsValid(value))
        {
            throw Invalid();
        }

        return value;
    }

    public static string RequireArtifactIdentifier(
        ReportProviderRequest request,
        string key)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.SafeParameters.TryGetValue(key, out var value)
            || value is null)
        {
            throw Invalid();
        }

        try
        {
            return ArtifactIds.Validate(value, key);
        }
        catch (ArgumentException)
        {
            throw Invalid();
        }
    }

    public static string RequireVersionToken(ReportProviderRequest request, string key)
    {
        var value = RequireText(request, key, 64);
        try
        {
            return ReportingIdentifiers.ValidateVersionToken(value, key);
        }
        catch (ReportingValidationException)
        {
            throw Invalid();
        }
    }

    public static DateTimeOffset? OptionalTimestamp(
        ReportProviderRequest request,
        string key)
    {
        var text = OptionalText(request, key, 100);
        if (text is null)
        {
            return null;
        }

        if (!DateTimeOffset.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
        {
            throw Invalid();
        }

        if (parsed == default)
        {
            throw Invalid();
        }

        return parsed;
    }

    public static int RequireVersion(ReportProviderRequest request, string key)
    {
        var text = RequireText(request, key, 16);
        if (!int.TryParse(
                text,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var version)
            || version < 1
            || version > ReportingLimits.MaxVersion)
        {
            throw Invalid();
        }

        return version;
    }

    private static bool ContainsControlCharacters(string value) =>
        value.Any(character => char.IsControl(character)
            && character is not '\n' and not '\r' and not '\t');

    private static ReportingValidationException Invalid() =>
        new(
            "The report request is not valid.",
            ReportingErrorCodes.ValidationFailed);
}
