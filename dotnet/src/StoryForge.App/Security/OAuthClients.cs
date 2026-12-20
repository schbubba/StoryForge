using System.Text.Json;

namespace StoryForge.App.Security;

/// <summary>
/// Manual OAuth client configuration for local and LAN MCP clients.
/// The file is operator-owned, data/oauth-clients.json, and never contains
/// secrets. Clients are public and use loopback redirects with PKCE.
/// </summary>
internal static class OAuthClientRegistry
{
    public const string FileName = "oauth-clients.json";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
    };

    public static OAuthClient? Find(string dataDirectory, string? clientId)
    {
        if (string.IsNullOrWhiteSpace(clientId))
        {
            return null;
        }

        return Load(dataDirectory)
            .FirstOrDefault(client =>
                string.Equals(client.ClientId, clientId.Trim(), StringComparison.Ordinal));
    }

    public static IReadOnlyList<OAuthClient> Load(string dataDirectory)
    {
        var path = Path.Combine(dataDirectory, FileName);
        if (!File.Exists(path))
        {
            return [];
        }

        try
        {
            var config = JsonSerializer.Deserialize<OAuthClientFile>(
                File.ReadAllText(path),
                Json);
            if (config?.Clients is null)
            {
                return [];
            }

            var clients = new List<OAuthClient>();
            foreach (var item in config.Clients)
            {
                if (item is null || string.IsNullOrWhiteSpace(item.ClientId))
                {
                    continue;
                }

                var redirectUris = (item.RedirectUris ?? [])
                    .Where(uri => !string.IsNullOrWhiteSpace(uri))
                    .Select(uri => uri.Trim())
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                if (redirectUris.Length == 0)
                {
                    continue;
                }

                var scopes = (item.Scopes is { Length: > 0 }
                        ? item.Scopes
                        : ["read", "run"])
                    .Where(scope => !string.IsNullOrWhiteSpace(scope))
                    .Select(scope => scope.Trim())
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                clients.Add(new OAuthClient(
                    item.ClientId.Trim(),
                    string.IsNullOrWhiteSpace(item.ClientName)
                        ? item.ClientId.Trim()
                        : item.ClientName.Trim(),
                    redirectUris,
                    scopes));
            }

            return clients;
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or JsonException)
        {
            return [];
        }
    }

    private sealed record OAuthClientFile(OAuthClientEntry[]? Clients);

    private sealed record OAuthClientEntry(
        string? ClientId,
        string? ClientName,
        string[]? RedirectUris,
        string[]? Scopes);
}
