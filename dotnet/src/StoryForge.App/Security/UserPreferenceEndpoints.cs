using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.Core.Users;

namespace StoryForge.App.Security;

/// <summary>Read and change the current user's safe preferences.</summary>
internal static class UserPreferenceEndpoints
{
    public static void Map(WebApplication app, SecurityService security)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(security);

        app.MapGet(
                "/api/user/preferences",
                (HttpContext context) =>
                {
                    var identity = context.Items["storivara.identity"] as AuthIdentity;
                    if (identity is null)
                    {
                        return Results.Json(
                            new { error = "Authentication required." },
                            statusCode: StatusCodes.Status401Unauthorized);
                    }

                    var stored = security.Store.GetPreferences(identity.UserId);
                    return Results.Json(JsonNode.Parse(stored.PreferencesJson));
                })
            .WithMetadata(new RequiredScope("read"));

        app.MapPatch(
                "/api/user/preferences",
                async (HttpContext context) =>
                {
                    var identity = context.Items["storivara.identity"] as AuthIdentity;
                    if (identity is null)
                    {
                        return Results.Json(
                            new { error = "Authentication required." },
                            statusCode: StatusCodes.Status401Unauthorized);
                    }

                    string patchJson;
                    try
                    {
                        using var document = await JsonDocument
                            .ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted)
                            .ConfigureAwait(false);
                        if (document.RootElement.ValueKind != JsonValueKind.Object)
                        {
                            return Results.BadRequest(
                                new { error = "Preferences must be a JSON object." });
                        }

                        var root = document.RootElement;
                        patchJson = root.TryGetProperty("preferences", out var wrapped)
                            && root.EnumerateObject().Count() == 1
                            && wrapped.ValueKind is JsonValueKind.Object or JsonValueKind.Null
                                ? wrapped.GetRawText()
                                : root.GetRawText();
                    }
                    catch (JsonException)
                    {
                        return Results.BadRequest(
                            new { error = "Preferences must be a JSON object." });
                    }

                    try
                    {
                        var current = security.Store.GetPreferences(identity.UserId);
                        var merged = UserPreferences.Merge(
                            current.PreferencesJson,
                            patchJson);
                        var saved = security.Store.SetPreferences(identity.UserId, merged);
                        return Results.Json(JsonNode.Parse(saved.PreferencesJson));
                    }
                    catch (ArgumentException exception)
                    {
                        return Results.BadRequest(new { error = exception.Message });
                    }
                })
            .WithMetadata(new RequiredScope("admin"));
    }
}
