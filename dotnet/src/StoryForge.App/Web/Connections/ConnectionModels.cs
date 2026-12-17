using System.Text.Json;
using System.Text.Json.Serialization;

namespace StoryForge.App.Web.Connections;

/// <summary>One stored connection metadata row. It never holds a secret.</summary>
internal sealed record ConnectionRecord(
    string ConnectionId,
    string? OwnerUserId,
    string ServiceKind,
    string Label,
    string? AccountLabel,
    string AuthScheme,
    string PublicConfigJson,
    string SecretRef,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? VerifiedAt,
    string? VerificationJson = null);

internal sealed record ConnectionGrantRecord(
    string GrantId,
    string ProjectId,
    string ConnectionId,
    string ServiceKind,
    IReadOnlyList<string> Operations,
    string GrantedByUserId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? RevokedAt);

internal sealed record ConnectionDefaultRecord(
    string ProjectId,
    string ServiceKind,
    string ConnectionId);

/// <summary>One connection as an API caller sees it. It never carries a secret.</summary>
public sealed record ConnectionDto(
    string ConnectionId,
    string? OwnerUserId,
    string ServiceKind,
    string Label,
    string? AccountLabel,
    string Status,
    bool SecretSet,
    DateTimeOffset? VerifiedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    ConnectionVerificationSummaryDto? Verification);

/// <summary>Non-secret summary of the latest connection verification attempt.</summary>
public sealed record ConnectionVerificationSummaryDto(
    bool Passed,
    int StatusCode,
    double LatencyMs,
    DateTimeOffset CheckedAt,
    string Detail);

/// <summary>Every visible connection.</summary>
public sealed record ConnectionListDto(IReadOnlyList<ConnectionDto> Connections);

/// <summary>Creates user connection metadata. Secret fields are refused.</summary>
public sealed class ConnectionCreateRequestDto
{
    public string? ServiceKind { get; init; }

    public string? Label { get; init; }

    public string? AccountLabel { get; init; }

    public JsonElement? PublicConfig { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Additional { get; init; }
}

/// <summary>Changes non-secret connection metadata. A secret change is refused.</summary>
public sealed class ConnectionUpdateRequestDto
{
    public string? Label { get; init; }

    public string? AccountLabel { get; init; }

    public string? Status { get; init; }

    public JsonElement? PublicConfig { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Additional { get; init; }
}

/// <summary>Write-only connection credential change. Only apiKey travels here.</summary>
public sealed record ConnectionCredentialStatusDto(
    string ConnectionId,
    bool ApiKeySet,
    string ApiKeySource,
    bool RestartRequired,
    string? Warning);

/// <summary>Grants selected operations on one connection to a project.</summary>
public sealed class ConnectionGrantRequestDto
{
    public IReadOnlyList<string>? Operations { get; init; }

    public bool? Default { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Additional { get; init; }
}

/// <summary>One active project grant with non-secret connection metadata.</summary>
public sealed record ProjectConnectionGrantDto(
    string GrantId,
    string ProjectId,
    string ConnectionId,
    string ServiceKind,
    string Label,
    string ConnectionStatus,
    IReadOnlyList<string> Operations,
    bool IsDefault,
    string GrantedByUserId,
    DateTimeOffset CreatedAt);

/// <summary>Active grants for one project.</summary>
public sealed record ProjectConnectionGrantListDto(
    IReadOnlyList<ProjectConnectionGrantDto> Grants);

/// <summary>A connection route failure with its HTTP status.</summary>
public sealed class ConnectionException : Exception
{
    public ConnectionException(int statusCode, string message, string? code = null)
        : base(message)
    {
        StatusCode = statusCode;
        Code = code;
    }

    public int StatusCode { get; }

    public string? Code { get; }

    public static ConnectionException BadPayload() =>
        new(
            502,
            "The inference service returned a connection payload this host does not understand.");
}
