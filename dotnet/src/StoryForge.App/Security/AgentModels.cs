using System.Security.Cryptography;
using System.Text;

namespace StoryForge.App.Security;

internal sealed record AgentRecord(
    string AgentId,
    string ServiceIdentityId,
    string OrganizationId,
    string Name,
    string? Description,
    string Status,
    string? CreatedByUserId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<string> OrganizationRoles,
    int CurrentInstructionRevision,
    string Instructions,
    string InstructionsSha256);

internal sealed record AgentRevisionRecord(
    string AgentId,
    int Revision,
    string Instructions,
    string InstructionsSha256,
    string? CreatedByUserId,
    DateTimeOffset CreatedAt);

internal sealed record AgentInstructionsUpdateResult(
    AgentRecord Agent,
    bool Changed,
    AgentRevisionRecord? NewRevision,
    int PreviousRevision);

internal sealed record AgentStatusChange(
    AgentRecord Agent,
    string PreviousStatus,
    bool Changed,
    IReadOnlyList<string> RevokedTokenIds);

internal sealed record AgentUpdateResult(
    AgentRecord Agent,
    bool DetailsChanged,
    bool InstructionsChanged,
    AgentRevisionRecord? NewRevision,
    int PreviousRevision,
    bool RolesChanged);

internal sealed record AgentCreateCommand(
    string OrganizationId,
    string? Name,
    string? Description,
    string? Instructions,
    IReadOnlyList<string>? OrganizationRoles,
    DateTimeOffset? TokenExpiresAt = null,
    string? TokenName = null);

internal sealed record CreatedAgent(
    AgentRecord Agent,
    string TokenId,
    string TokenPrefix,
    string Token,
    string[] Scopes,
    DateTimeOffset? ExpiresAt);

internal sealed record CreatedAgentToken(
    string AgentId,
    string ServiceIdentityId,
    string TokenId,
    string Name,
    string Prefix,
    string Token,
    string[] Scopes,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset CreatedAt);

/// <summary>Instruction normalization, byte limit and SHA-256 verification.</summary>
internal static class AgentInstructions
{
    public const int MaxBytes = 65536;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static (string Instructions, string Sha256) Normalize(string? value)
    {
        if (value is null)
        {
            throw new ArgumentException("Agent instructions are required.");
        }

        var builder = new StringBuilder(value.Length);
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (character == '\r')
            {
                if (index + 1 < value.Length && value[index + 1] == '\n')
                {
                    index++;
                }

                builder.Append('\n');
                continue;
            }

            if (character is '\n' or '\t')
            {
                builder.Append(character);
                continue;
            }

            if (char.IsControl(character))
            {
                throw new ArgumentException(
                    "Agent instructions cannot contain control characters other than line breaks and tabs.");
            }

            builder.Append(character);
        }

        var normalized = builder.ToString();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            throw new ArgumentException("Agent instructions are required.");
        }

        byte[] bytes;
        try
        {
            bytes = StrictUtf8.GetBytes(normalized);
        }
        catch (EncoderFallbackException)
        {
            throw new ArgumentException("Agent instructions must be valid UTF-8 text.");
        }

        if (bytes.Length > MaxBytes)
        {
            throw new ArgumentException(
                $"Agent instructions must be at most {MaxBytes} bytes of normalized UTF-8 content.");
        }

        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        return (normalized, hash);
    }

    public static string ComputeSha256(string instructions)
    {
        ArgumentNullException.ThrowIfNull(instructions);
        var bytes = StrictUtf8.GetBytes(instructions);
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    public static void Verify(string instructions, string sha256)
    {
        var actual = ComputeSha256(instructions);
        if (!string.Equals(actual, sha256, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Stored agent instruction hash does not match the normalized text.");
        }
    }
}

internal static class AgentRules
{
    public static string NormalizeName(string? value)
    {
        var text = (value ?? string.Empty).Trim();
        if (text.Length == 0 || text.Length > 120 || text.Any(char.IsControl))
        {
            throw new ArgumentException(
                "Agent name must be 1 to 120 characters without control characters.");
        }

        return text;
    }

    public static string? NormalizeDescription(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var text = value.Trim();
        if (text.Length == 0)
        {
            return null;
        }

        if (text.Length > 500 || text.Any(char.IsControl))
        {
            throw new ArgumentException(
                "description must be at most 500 characters without control characters.");
        }

        return text;
    }

    public static string[] NormalizeRoles(IReadOnlyList<string>? requested)
    {
        var roles = RbacCatalog.ValidateRoles(requested ?? [], requireAtLeastOne: false);
        if (roles.Contains(RbacRoles.Owner, StringComparer.Ordinal))
        {
            throw new ArgumentException(
                "The owner role cannot be assigned to an agent.");
        }

        return roles.OrderBy(RoleOrder).ToArray();
    }

    private static int RoleOrder(string role) => role switch
    {
        RbacRoles.Owner => 0,
        RbacRoles.Administrator => 1,
        RbacRoles.Manager => 2,
        RbacRoles.Contributor => 3,
        RbacRoles.Viewer => 4,
        _ => 5,
    };
}

internal static class AgentTokenRules
{
    public const string AgentScope = "agent";

    public static readonly string[] FixedScopes = ["read", AgentScope];

    public static void RejectForNonAgent(IEnumerable<string>? scopes)
    {
        if (scopes is not null && scopes.Contains(AgentScope, StringComparer.Ordinal))
        {
            throw new ArgumentException(
                "The agent scope is valid only on agent-linked service identity tokens.");
        }
    }

    public static bool HasDisallowedPersistedScopes(IEnumerable<string>? scopes) =>
        scopes is not null
        && scopes.Any(scope =>
            !string.Equals(scope, "read", StringComparison.Ordinal)
            && !string.Equals(scope, "run", StringComparison.Ordinal)
            && !string.Equals(scope, AgentScope, StringComparison.Ordinal));

    public static string[] Validate(IEnumerable<string>? requested)
    {
        var scopes = requested?
            .Select(scope => (scope ?? string.Empty).Trim())
            .Where(scope => scope.Length > 0)
            .ToArray() ?? [];
        if (scopes.Length != FixedScopes.Length
            || scopes.Distinct(StringComparer.Ordinal).Count() != FixedScopes.Length
            || !FixedScopes.All(scope => scopes.Contains(scope, StringComparer.Ordinal)))
        {
            throw new ArgumentException(
                "Agent token scopes must be exactly read and agent.");
        }

        return FixedScopes.ToArray();
    }
}
