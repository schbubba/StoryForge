using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web.Workflows;

namespace StoryForge.App.Web.Connections;

/// <summary>
/// Connection and project grant routes. Secrets never enter a request body on
/// metadata routes, and no response carries a secret value.
/// </summary>
internal static class ConnectionEndpoints
{
    public static void Map(
        WebApplication app,
        ConnectionService service,
        AuditTrail? audit = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(service);

        app.MapGet(
                "/api/connections",
                async (HttpContext context, CancellationToken cancellationToken) =>
                {
                    try
                    {
                        return Results.Ok(await service.ListAsync(
                            cancellationToken,
                            RbacEndpointSupport.UserId(context)));
                    }
                    catch (ConnectionException exception)
                    {
                        return Failure(exception);
                    }
                })
            .WithMetadata(new RequiredScope("read"));

        app.MapPost(
                "/api/connections",
                async (HttpContext context, CancellationToken cancellationToken) =>
                {
                    var (request, error) = await ReadBodyAsync<ConnectionCreateRequestDto>(
                            context.Request,
                            cancellationToken)
                        .ConfigureAwait(false);
                    if (error is not null)
                    {
                        return error;
                    }

                    if (UnknownField(request!.Additional, refusedAsSecret: true) is { } unknown)
                    {
                        return unknown;
                    }

                    if (audit is not null
                        && AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                    {
                        return unavailable;
                    }

                    try
                    {
                        var created = await service.CreateAsync(
                                request,
                                cancellationToken,
                                RbacEndpointSupport.UserId(context))
                            .ConfigureAwait(false);
                        AuditEndpointSupport.Record(
                            context,
                            audit,
                            "connection.created",
                            "credentials",
                            "create",
                            "success",
                            "info",
                            "connection",
                            created.ConnectionId,
                            new
                            {
                                connectionId = created.ConnectionId,
                                serviceKind = created.ServiceKind,
                                status = created.Status,
                                secretSet = created.SecretSet,
                            });
                        return Results.Created("/api/connections", created);
                    }
                    catch (ConnectionException exception)
                    {
                        return Failure(exception);
                    }
                })
            .WithMetadata(new RequiredScope("admin"));

        app.MapPatch(
                "/api/connections/{connectionId}",
                async (
                    string connectionId,
                    HttpContext context,
                    CancellationToken cancellationToken) =>
                {
                    if (string.IsNullOrWhiteSpace(connectionId))
                    {
                        return BadId();
                    }

                    var (request, error) = await ReadBodyAsync<ConnectionUpdateRequestDto>(
                            context.Request,
                            cancellationToken)
                        .ConfigureAwait(false);
                    if (error is not null)
                    {
                        return error;
                    }

                    if (request!.Additional is { Count: > 0 } extra)
                    {
                        return SecretOrUnknownField(extra);
                    }

                    if (audit is not null
                        && AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                    {
                        return unavailable;
                    }

                    try
                    {
                        var updated = await service.UpdateAsync(
                            connectionId,
                            request,
                            cancellationToken,
                            RbacEndpointSupport.UserId(context));
                        AuditEndpointSupport.Record(
                            context,
                            audit,
                            "connection.updated",
                            "credentials",
                            "update",
                            "success",
                            "info",
                            "connection",
                            updated.ConnectionId,
                            new
                            {
                                connectionId = updated.ConnectionId,
                                serviceKind = updated.ServiceKind,
                                status = updated.Status,
                                labelChanged = request.Label is not null,
                                accountLabelChanged = request.AccountLabel is not null,
                                publicConfigChanged = request.PublicConfig is not null,
                            });
                        return Results.Ok(updated);
                    }
                    catch (ConnectionException exception)
                    {
                        return Failure(exception);
                    }
                })
            .WithMetadata(new RequiredScope("admin"));

        app.MapDelete(
                "/api/connections/{connectionId}",
                async (string connectionId, HttpContext context, CancellationToken cancellationToken) =>
                {
                    if (string.IsNullOrWhiteSpace(connectionId))
                    {
                        return BadId();
                    }

                    if (audit is not null
                        && AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                    {
                        return unavailable;
                    }

                    try
                    {
                        await service.DisableAsync(
                            connectionId,
                            cancellationToken,
                            RbacEndpointSupport.UserId(context));
                        AuditEndpointSupport.Record(
                            context,
                            audit,
                            "connection.disabled",
                            "credentials",
                            "disable",
                            "success",
                            "info",
                            "connection",
                            connectionId,
                            new { connectionId });
                        return Results.NoContent();
                    }
                    catch (ConnectionException exception)
                    {
                        return Failure(exception);
                    }
                })
            .WithMetadata(new RequiredScope("admin"));

        app.MapPut(
                "/api/connections/{connectionId}/credential",
                async (
                    string connectionId,
                    HttpContext context,
                    CancellationToken cancellationToken) =>
                {
                    if (string.IsNullOrWhiteSpace(connectionId))
                    {
                        return BadId();
                    }

                    var (apiKey, error) = await ReadCredentialBodyAsync(
                            context.Request,
                            cancellationToken)
                        .ConfigureAwait(false);
                    if (error is not null)
                    {
                        return error;
                    }

                    if (audit is not null
                        && AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                    {
                        return unavailable;
                    }

                    try
                    {
                        using var delegation = HostDelegationContext.Use(context);
                        var credential = await service.UpdateCredentialAsync(
                            connectionId,
                            apiKey,
                            cancellationToken,
                            RbacEndpointSupport.UserId(context));
                        AuditEndpointSupport.Record(
                            context,
                            audit,
                            "connection.credential.updated",
                            "credentials",
                            "update_credential",
                            "success",
                            "info",
                            "connection",
                            connectionId,
                            new
                            {
                                connectionId,
                                apiKeySet = credential.ApiKeySet,
                                cleared = apiKey is null,
                            });
                        return Results.Ok(credential);
                    }
                    catch (ConnectionException exception)
                    {
                        return Failure(exception);
                    }
                })
            .WithMetadata(new RequiredScope("admin"));

        app.MapPost(
                "/api/connections/{connectionId}/verify",
                async (string connectionId, HttpContext context, CancellationToken cancellationToken) =>
                {
                    if (string.IsNullOrWhiteSpace(connectionId))
                    {
                        return BadId();
                    }

                    if (audit is not null
                        && AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                    {
                        return unavailable;
                    }

                    try
                    {
                        using var delegation = HostDelegationContext.Use(context);
                        var verified = await service.VerifyAsync(
                            connectionId,
                            cancellationToken,
                            RbacEndpointSupport.UserId(context));
                        AuditEndpointSupport.Record(
                            context,
                            audit,
                            "connection.verified",
                            "credentials",
                            "verify",
                            verified.Verification?.Passed == true
                                ? "success"
                                : "failure",
                            "info",
                            "connection",
                            connectionId,
                            new
                            {
                                connectionId,
                                serviceKind = verified.ServiceKind,
                                passed = verified.Verification?.Passed,
                                statusCode = verified.Verification?.StatusCode,
                            });
                        return Results.Ok(verified);
                    }
                    catch (ConnectionException exception)
                    {
                        return Failure(exception);
                    }
                })
            .WithMetadata(new RequiredScope("admin"));

        app.MapGet(
                "/api/projects/{projectId}/connections",
                (string projectId, HttpContext context) =>
                {
                    try
                    {
                        return Results.Ok(service.ListGrants(
                            projectId,
                            RbacEndpointSupport.UserId(context)));
                    }
                    catch (ConnectionException exception)
                    {
                        return Failure(exception);
                    }
                })
            .WithMetadata(new RequiredScope("read"));

        app.MapPut(
                "/api/projects/{projectId}/connections/{connectionId}",
                async (
                    string projectId,
                    string connectionId,
                    HttpContext context,
                    CancellationToken cancellationToken) =>
                {
                    if (string.IsNullOrWhiteSpace(connectionId))
                    {
                        return BadId();
                    }

                    var (request, error) = await ReadBodyAsync<ConnectionGrantRequestDto>(
                            context.Request,
                            cancellationToken)
                        .ConfigureAwait(false);
                    if (error is not null)
                    {
                        return error;
                    }

                    if (UnknownField(request!.Additional) is { } unknown)
                    {
                        return unknown;
                    }

                    if (audit is not null
                        && AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                    {
                        return unavailable;
                    }

                    try
                    {
                        var grant = await service.PutGrantAsync(
                            projectId,
                            connectionId,
                            request,
                            cancellationToken,
                            RbacEndpointSupport.UserId(context));
                        AuditEndpointSupport.Record(
                            context,
                            audit,
                            "project.connection.granted",
                            "authorization",
                            "grant",
                            "success",
                            "info",
                            "project",
                            projectId,
                            new
                            {
                                grantId = grant.GrantId,
                                projectId,
                                connectionId,
                                serviceKind = grant.ServiceKind,
                                operations = grant.Operations,
                                isDefault = grant.IsDefault,
                                connectionStatus = grant.ConnectionStatus,
                            });
                        return Results.Ok(grant);
                    }
                    catch (ConnectionException exception)
                    {
                        return Failure(exception);
                    }
                })
            .WithMetadata(new RequiredScope("admin"));

        app.MapDelete(
                "/api/projects/{projectId}/connections/{connectionId}",
                (string projectId, string connectionId, HttpContext context) =>
                {
                    if (string.IsNullOrWhiteSpace(connectionId))
                    {
                        return BadId();
                    }

                    if (audit is not null
                        && AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                    {
                        return unavailable;
                    }

                    try
                    {
                        service.RevokeGrant(
                            projectId,
                            connectionId,
                            RbacEndpointSupport.UserId(context));
                        AuditEndpointSupport.Record(
                            context,
                            audit,
                            "project.connection.revoked",
                            "authorization",
                            "revoke_grant",
                            "success",
                            "info",
                            "project",
                            projectId,
                            new { projectId, connectionId });
                        return Results.NoContent();
                    }
                    catch (ConnectionException exception)
                    {
                        return Failure(exception);
                    }
                })
            .WithMetadata(new RequiredScope("admin"));
    }

    private static async Task<(T? Request, IResult? Error)> ReadBodyAsync<T>(
        HttpRequest http,
        CancellationToken cancellationToken)
        where T : class
    {
        if (!HasBody(http))
        {
            return (null, BadBody());
        }

        if (!http.HasJsonContentType())
        {
            return (null, NotJson());
        }

        try
        {
            var request = await http.ReadFromJsonAsync<T>(cancellationToken)
                .ConfigureAwait(false);
            return request is null ? (null, BadBody()) : (request, null);
        }
        catch (Exception exception) when (IsBadBody(exception))
        {
            return (null, BadBody());
        }
    }

    private static async Task<(string? ApiKey, IResult? Error)> ReadCredentialBodyAsync(
        HttpRequest http,
        CancellationToken cancellationToken)
    {
        if (!HasBody(http))
        {
            return (null, BadBody());
        }

        if (!http.HasJsonContentType())
        {
            return (null, NotJson());
        }

        try
        {
            using var document = await JsonDocument.ParseAsync(
                    http.Body,
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return (null, BadBody());
            }

            var present = false;
            string? apiKey = null;
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Name != "apiKey")
                {
                    return (
                        null,
                        Results.BadRequest(new WorkflowErrorResponseDto(
                            $"Unknown field '{property.Name}'.",
                            [])));
                }

                if (present)
                {
                    return (null, BadBody());
                }

                present = true;
                if (property.Value.ValueKind == JsonValueKind.Null)
                {
                    apiKey = null;
                }
                else if (property.Value.ValueKind == JsonValueKind.String)
                {
                    apiKey = property.Value.GetString();
                    if (string.IsNullOrWhiteSpace(apiKey))
                    {
                        return (
                            null,
                            Results.BadRequest(new WorkflowErrorResponseDto(
                                "apiKey must not be blank.",
                                [])));
                    }
                }
                else
                {
                    return (
                        null,
                        Results.BadRequest(new WorkflowErrorResponseDto(
                            "apiKey must be a string or null.",
                            [])));
                }
            }

            return present ? (apiKey, null) : (null, BadBody());
        }
        catch (JsonException)
        {
            return (null, BadBody());
        }
    }

    private static IResult SecretOrUnknownField(
        Dictionary<string, JsonElement> additional)
    {
        var name = additional.Keys.First();
        return IsSecretLikeName(name)
            ? Results.BadRequest(new WorkflowErrorResponseDto(
                $"Field '{name}' cannot change a connection secret; use the connection credential route to set or rotate it.",
                []))
            : Results.BadRequest(new WorkflowErrorResponseDto(
                $"Unknown field '{name}'.",
                []));
    }

    private static IResult? UnknownField(
        Dictionary<string, JsonElement>? additional,
        bool refusedAsSecret = false)
    {
        if (additional is not { Count: > 0 })
        {
            return null;
        }

        var name = additional.Keys.First();
        if (refusedAsSecret && IsSecretLikeName(name))
        {
            return Results.BadRequest(new WorkflowErrorResponseDto(
                $"Field '{name}' is not accepted; connection secrets are set only through the write-only connection credential route.",
                []));
        }

        return Results.BadRequest(new WorkflowErrorResponseDto(
            $"Unknown field '{name}'.",
            []));
    }

    private static bool IsSecretLikeName(string name)
    {
        var normalized = name
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .ToLowerInvariant();
        return normalized.Contains("secret", StringComparison.Ordinal)
            || normalized.Contains("token", StringComparison.Ordinal)
            || normalized.Contains("password", StringComparison.Ordinal)
            || normalized.Contains("passphrase", StringComparison.Ordinal)
            || normalized.Contains("apikey", StringComparison.Ordinal)
            || normalized.Contains("credential", StringComparison.Ordinal)
            || normalized.Contains("authorization", StringComparison.Ordinal)
            || normalized.Contains("privatekey", StringComparison.Ordinal);
    }

    private static bool HasBody(HttpRequest request) =>
        request.ContentLength is > 0
        || (request.ContentLength is null && request.HasJsonContentType());

    private static bool IsBadBody(Exception exception) =>
        exception is JsonException
            or NotSupportedException
            or InvalidOperationException;

    private static IResult NotJson() =>
        Results.BadRequest(new WorkflowErrorResponseDto(
            "The body must be JSON.",
            []));

    private static IResult BadBody() =>
        Results.BadRequest(new WorkflowErrorResponseDto(
            "The body is not a valid connection request.",
            []));

    private static IResult BadId() =>
        Results.BadRequest(new WorkflowErrorResponseDto(
            "The connection id must not be blank.",
            []));

    internal static IResult Failure(ConnectionException exception)
    {
        var error = new WorkflowErrorResponseDto(exception.Message, [], exception.Code);
        return exception.StatusCode switch
        {
            404 => Results.NotFound(error),
            409 => Results.Conflict(error),
            400 or 422 => Results.BadRequest(error),
            403 => Results.Json(error, statusCode: StatusCodes.Status403Forbidden),
            503 => Results.Json(error, statusCode: StatusCodes.Status503ServiceUnavailable),
            504 => Results.Json(
                error,
                statusCode: StatusCodes.Status504GatewayTimeout),
            _ => Results.Json(error, statusCode: StatusCodes.Status502BadGateway),
        };
    }
}
