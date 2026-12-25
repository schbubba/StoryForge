using System.Collections;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StoryForge.Reporting.Audit;

public sealed class ReportingAuditValidationException(string message) : Exception(message);

/// <summary>One mandatory reporting audit event before host envelope fields are added.</summary>
public sealed record ReportingAuditEvent(
    string EventType,
    string OrganizationId,
    string Action,
    string TargetType,
    string TargetId,
    IReadOnlyDictionary<string, object?> Metadata);

/// <summary>
/// Validates approved reporting audit events and safe metadata. Values are
/// identifiers, versions, counts, hashes, booleans or approved codes. Unknown
/// keys, free text, document bytes, row values, sensitive parameters, prompts,
/// paths, secrets and signed URLs are rejected before audit storage.
/// </summary>
public static partial class ReportingAuditContract
{
    public const string Category = ReportingAuditEvents.Category;
    public const string SuccessOutcome = "success";
    public const string FailureOutcome = "failure";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    private static readonly HashSet<string> VersionKeys = new(StringComparer.Ordinal)
    {
        "version",
        "reportVersion",
        "templateVersion",
        "artifactVersion",
    };

    private static readonly HashSet<string> HashKeys = new(StringComparer.Ordinal)
    {
        "snapshotHash",
        "outputHash",
    };

    private static readonly HashSet<string> NonNegativeIntKeys = new(StringComparer.Ordinal)
    {
        "rowCount",
        "byteCount",
    };

    private static readonly HashSet<string> BooleanKeys = new(StringComparer.Ordinal)
    {
        "truncated",
    };

    private static readonly string[] UnsafeValueFragments =
    [
        "secret",
        "password",
        "passphrase",
        "token",
        "bearer",
        "credential",
        "apikey",
        "api_key",
        "privatekey",
        "private_key",
        "prompt",
    ];

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.:+-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeToken();

    [GeneratedRegex("^[a-f0-9]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256Hex();

    /// <summary>
    /// Returns normalized metadata JSON with the organization id included. The
    /// event type must be one of the approved reporting event names.
    /// </summary>
    public static JsonElement Validate(ReportingAuditEvent auditEvent)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);
        if (string.IsNullOrWhiteSpace(auditEvent.EventType)
            || !ReportingAuditEvents.Definitions.TryGetValue(
                auditEvent.EventType,
                out var definition))
        {
            throw new ReportingAuditValidationException(
                "The reporting audit event type is not approved.");
        }

        ValidateToken(auditEvent.OrganizationId, "organizationId", 128);
        ValidateToken(auditEvent.Action, "action", 100);
        ValidateToken(auditEvent.TargetType, "targetType", 64);
        ValidateToken(auditEvent.TargetId, "targetId", 200);

        if (auditEvent.Metadata is null)
        {
            throw new ReportingAuditValidationException(
                "Reporting audit metadata is required.");
        }

        var supplied = auditEvent.Metadata;
        if (supplied.ContainsKey("organizationId"))
        {
            throw new ReportingAuditValidationException(
                "organizationId is reserved for the audit envelope.");
        }

        foreach (var key in supplied.Keys)
        {
            if (!definition.Allows(key))
            {
                throw new ReportingAuditValidationException(
                    "Reporting audit metadata contains a key that is not approved for this event.");
            }
        }

        foreach (var key in definition.RequiredKeys)
        {
            if (!supplied.ContainsKey(key))
            {
                throw new ReportingAuditValidationException(
                    $"Metadata key '{key}' is required for this reporting event.");
            }
        }

        var normalized = new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["organizationId"] = auditEvent.OrganizationId,
        };
        foreach (var pair in supplied)
        {
            if (definition.ArrayKeys.Contains(pair.Key, StringComparer.Ordinal))
            {
                normalized[pair.Key] = ValidateArray(
                    pair.Key,
                    pair.Value,
                    requireNonEmpty: string.Equals(
                            pair.Key,
                            "changedFields",
                            StringComparison.Ordinal)
                        || string.Equals(
                            pair.Key,
                            "sourceRefs",
                            StringComparison.Ordinal));
                continue;
            }

            if (VersionKeys.Contains(pair.Key))
            {
                normalized[pair.Key] = ValidateVersion(pair.Key, pair.Value);
                continue;
            }

            if (HashKeys.Contains(pair.Key))
            {
                normalized[pair.Key] = ValidateHash(pair.Key, pair.Value);
                continue;
            }

            if (NonNegativeIntKeys.Contains(pair.Key))
            {
                normalized[pair.Key] = ValidateNonNegativeInt(pair.Key, pair.Value);
                continue;
            }

            if (BooleanKeys.Contains(pair.Key))
            {
                normalized[pair.Key] = ValidateBool(pair.Key, pair.Value);
                continue;
            }

            if (string.Equals(pair.Key, "format", StringComparison.Ordinal))
            {
                if (pair.Value is not string format || !ReportFormats.IsValid(format))
                {
                    throw new ReportingAuditValidationException(
                        "Metadata 'format' must be xlsx, docx or pdf.");
                }

                normalized[pair.Key] = format;
                continue;
            }

            if (string.Equals(pair.Key, "scopeKind", StringComparison.Ordinal))
            {
                if (pair.Value is not string scope || !ReportScopeKinds.IsValid(scope))
                {
                    throw new ReportingAuditValidationException(
                        "Metadata 'scopeKind' must be project or organization.");
                }

                normalized[pair.Key] = scope;
                continue;
            }

            normalized[pair.Key] = ValidateTokenValue(
                pair.Key,
                pair.Value,
                MaxTokenLength(pair.Key));
        }

        var normalizedMetadata = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var pair in normalized)
        {
            normalizedMetadata[pair.Key] = pair.Value;
        }

        ValidateSemantics(auditEvent.EventType, normalizedMetadata);
        return JsonSerializer.SerializeToElement(normalizedMetadata, Json);
    }

    private static int MaxTokenLength(string key) => key switch
    {
        "changedFields" => 64,
        "rendererVersion" => 64,
        "outcome" => 64,
        "errorCode" or "reasonCode" => 100,
        "projectId" or "reportKey" or "templateKey" or "artifactId"
            or "generationId" or "rendererId" or "idempotencyKey" => 128,
        _ => 128,
    };

    private static void ValidateSemantics(
        string eventType,
        IReadOnlyDictionary<string, object?> metadata)
    {
        if (metadata.TryGetValue("scopeKind", out var scopeValue)
            && scopeValue is string scope)
        {
            var hasProject = metadata.TryGetValue("projectId", out var projectValue)
                && projectValue is string;
            if (scope == ReportScopeKinds.Project && !hasProject)
            {
                throw new ReportingAuditValidationException(
                    "Project-scoped reporting metadata requires projectId.");
            }

            if (scope == ReportScopeKinds.Organization && hasProject)
            {
                throw new ReportingAuditValidationException(
                    "Organization-scoped reporting metadata must not include projectId.");
            }
        }

        if (string.Equals(eventType, ReportingAuditEvents.Generated, StringComparison.Ordinal))
        {
            var hasArtifactId = metadata.TryGetValue("artifactId", out _);
            var hasArtifactVersion = metadata.TryGetValue("artifactVersion", out _);
            if (hasArtifactId != hasArtifactVersion)
            {
                throw new ReportingAuditValidationException(
                    "Reporting generated metadata must include artifactId and artifactVersion together.");
            }
        }

        if (metadata.TryGetValue("byteCount", out var byteCount)
            && byteCount is long bytes
            && bytes > ReportingLimits.MaxOutputBytes)
        {
            throw new ReportingAuditValidationException(
                "Metadata 'byteCount' exceeds the approved output limit.");
        }
    }

    private static string ValidateHash(string key, object? value)
    {
        if (value is not string text || !Sha256Hex().IsMatch(text))
        {
            throw new ReportingAuditValidationException(
                $"Metadata '{key}' must be a lowercase 64-character SHA-256 hex digest.");
        }

        return text;
    }

    private static long ValidateVersion(string key, object? value)
    {
        long number = value switch
        {
            int intValue => intValue,
            long longValue => longValue,
            _ => throw new ReportingAuditValidationException(
                $"Metadata '{key}' must be a positive version number."),
        };
        if (number < 1 || number > ReportingLimits.MaxVersion)
        {
            throw new ReportingAuditValidationException(
                $"Metadata '{key}' must be between 1 and {ReportingLimits.MaxVersion}.");
        }

        return number;
    }

    private static long ValidateNonNegativeInt(string key, object? value)
    {
        long number = value switch
        {
            int intValue => intValue,
            long longValue => longValue,
            _ => throw new ReportingAuditValidationException(
                $"Metadata '{key}' must be a non-negative integer."),
        };
        if (number < 0)
        {
            throw new ReportingAuditValidationException(
                $"Metadata '{key}' must be a non-negative integer.");
        }

        return number;
    }

    private static bool ValidateBool(string key, object? value)
    {
        if (value is bool flag)
        {
            return flag;
        }

        throw new ReportingAuditValidationException(
            $"Metadata '{key}' must be a boolean.");
    }

    private static string ValidateTokenValue(string key, object? value, int maxLength)
    {
        if (value is not string text)
        {
            throw new ReportingAuditValidationException(
                $"Metadata '{key}' must be a safe identifier value.");
        }

        ValidateToken(text, key, maxLength);
        return text;
    }

    private static IReadOnlyList<string> ValidateArray(
        string key,
        object? value,
        bool requireNonEmpty)
    {
        if (value is string || value is not IEnumerable enumerable)
        {
            throw new ReportingAuditValidationException(
                $"Metadata '{key}' must be a list of safe identifiers.");
        }

        var result = new List<string>();
        foreach (var item in enumerable)
        {
            if (result.Count >= 64)
            {
                throw new ReportingAuditValidationException(
                    $"Metadata '{key}' has too many values.");
            }

            if (item is not string text)
            {
                throw new ReportingAuditValidationException(
                    $"Metadata '{key}' must be a list of safe identifiers.");
            }

            ValidateToken(
                text,
                key,
                string.Equals(key, "changedFields", StringComparison.Ordinal) ? 64 : 200);
            result.Add(text);
        }

        if (requireNonEmpty && result.Count == 0)
        {
            throw new ReportingAuditValidationException(
                $"Metadata '{key}' must contain at least one value.");
        }

        return result;
    }

    private static void ValidateToken(string? value, string key, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > maxLength
            || !SafeToken().IsMatch(value)
            || UnsafeValueFragments.Any(fragment =>
                value.Contains(fragment, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ReportingAuditValidationException(
                $"Metadata '{key}' must be a bounded safe identifier.");
        }
    }
}
