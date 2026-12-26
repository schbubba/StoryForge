using System.Text.RegularExpressions;

namespace StoryForge.Operations;

/// <summary>
/// Canonical Operations integration secret references. A reference names only
/// its organization and connection; secret values live in the runtime managed
/// vault under a fixed-length opaque key.
/// </summary>
public static partial class IntegrationSecretReferences
{
    public static string BuildReference(string organizationId, string connectionId) =>
        $"vault://integrations/{organizationId}/{connectionId}";

    public static bool TryParse(
        string? reference,
        out string organizationId,
        out string connectionId)
    {
        organizationId = string.Empty;
        connectionId = string.Empty;
        if (string.IsNullOrWhiteSpace(reference))
        {
            return false;
        }

        var match = ReferencePattern().Match(reference);
        if (!match.Success)
        {
            return false;
        }

        organizationId = match.Groups[1].Value;
        connectionId = match.Groups[2].Value;
        return true;
    }

    [GeneratedRegex(
        "^vault://integrations/([A-Za-z0-9][A-Za-z0-9_.-]{0,127})/([A-Za-z0-9][A-Za-z0-9_.-]{0,127})$",
        RegexOptions.CultureInvariant)]
    private static partial Regex ReferencePattern();
}
