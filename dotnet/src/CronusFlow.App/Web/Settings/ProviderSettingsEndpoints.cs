using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.App.Web.Workflows;

namespace CronusFlow.App.Web.Settings;

/// <summary>
/// Provider settings under the settings API. The runtime owns the provider and
/// its key; these routes return no key and log no body.
/// </summary>
internal static class ProviderSettingsEndpoints
{
    public static void Map(
        WebApplication app,
        ProviderSettingsService service,
        AuditTrail? audit = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(service);

        app.MapGet(
                "/api/settings/providers",
                async (CancellationToken cancellationToken) =>
                {
                    try
                    {
                        return Results.Ok(new ProviderSettingsListDto(
                            await service.ListAsync(cancellationToken)));
                    }
                    catch (ProviderSettingsException exception)
                    {
                        return Failure(exception);
                    }
                })
            .WithMetadata(new RequiredScope("read"));

        app.MapPost(
                "/api/settings/providers/{providerId}/verify",
                async (
                    string providerId,
                    HttpRequest http,
                    HttpContext context,
                    CancellationToken cancellationToken) =>
                {
                    if (string.IsNullOrWhiteSpace(providerId))
                    {
                        return BadProviderId();
                    }

                    // The body is optional: no body tests the saved endpoint. It
                    // is read here rather than bound, so an absent body is the
                    // same request in every host configuration.
                    ProviderVerificationRequestDto request;
                    if (HasBody(http))
                    {
                        if (!http.HasJsonContentType())
                        {
                            return NotJson();
                        }

                        try
                        {
                            request = await http.ReadFromJsonAsync<ProviderVerificationRequestDto>(
                                    cancellationToken)
                                ?? new ProviderVerificationRequestDto();
                        }
                        catch (Exception exception) when (IsBadBody(exception))
                        {
                            return BadBody("provider verification request");
                        }
                    }
                    else
                    {
                        request = new ProviderVerificationRequestDto();
                    }

                    if (UnknownField(request.Additional) is { } unknown)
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
                        using var delegation = HostDelegationContext.Use(context);
                        var verified = await service.VerifyAsync(
                            providerId,
                            request.BaseUrl,
                            cancellationToken);
                        AuditEndpointSupport.Record(
                            context,
                            audit,
                            "provider.verified",
                            "credentials",
                            "verify",
                            "success",
                            "info",
                            "provider",
                            providerId,
                            new
                            {
                                providerId,
                                healthMethod = verified.HealthMethod,
                                statusCode = verified.StatusCode,
                                latencyMs = verified.LatencyMs,
                            });
                        return Results.Ok(verified);
                    }
                    catch (ProviderSettingsException exception)
                    {
                        AuditEndpointSupport.Record(
                            context,
                            audit,
                            "provider.verified",
                            "credentials",
                            "verify",
                            "failure",
                            "warning",
                            "provider",
                            providerId,
                            new { providerId, statusCode = exception.StatusCode });
                        return Failure(exception);
                    }
                })
            .WithMetadata(new RequiredScope("admin"));

        app.MapPut(
                "/api/settings/providers/{providerId}/credential",
                async (
                    string providerId,
                    HttpRequest http,
                    HttpContext context,
                    CancellationToken cancellationToken) =>
                {
                    if (string.IsNullOrWhiteSpace(providerId))
                    {
                        return BadProviderId();
                    }

                    if (!HasBody(http))
                    {
                        return BadBody("provider credential request");
                    }

                    if (!http.HasJsonContentType())
                    {
                        return NotJson();
                    }

                    string? apiKey;
                    try
                    {
                        using var document = await System.Text.Json.JsonDocument.ParseAsync(
                            http.Body,
                            cancellationToken: cancellationToken);
                        if (document.RootElement.ValueKind
                            != System.Text.Json.JsonValueKind.Object)
                        {
                            return BadBody("provider credential request");
                        }

                        var present = false;
                        apiKey = null;
                        foreach (var property in document.RootElement.EnumerateObject())
                        {
                            if (property.Name != "apiKey")
                            {
                                return UnknownField(
                                    new Dictionary<string, System.Text.Json.JsonElement>
                                    {
                                        [property.Name] = property.Value,
                                    });
                            }

                            if (present)
                            {
                                return BadBody("provider credential request");
                            }

                            present = true;
                            if (property.Value.ValueKind
                                == System.Text.Json.JsonValueKind.Null)
                            {
                                apiKey = null;
                            }
                            else if (property.Value.ValueKind
                                == System.Text.Json.JsonValueKind.String)
                            {
                                apiKey = property.Value.GetString();
                                if (string.IsNullOrWhiteSpace(apiKey))
                                {
                                    return Results.BadRequest(new WorkflowErrorResponseDto(
                                        "apiKey must not be blank.", []));
                                }
                            }
                            else
                            {
                                return Results.BadRequest(new WorkflowErrorResponseDto(
                                    "apiKey must be a string or null.", []));
                            }
                        }

                        if (!present)
                        {
                            return BadBody("provider credential request");
                        }
                    }
                    catch (System.Text.Json.JsonException)
                    {
                        return BadBody("provider credential request");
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
                            providerId,
                            apiKey,
                            cancellationToken);
                        AuditEndpointSupport.Record(
                            context,
                            audit,
                            "provider.credential.updated",
                            "credentials",
                            "update_credential",
                            "success",
                            "info",
                            "provider",
                            providerId,
                            new
                            {
                                providerId,
                                apiKeySet = credential.ApiKeySet,
                                cleared = apiKey is null,
                            });
                        return Results.Ok(credential);
                    }
                    catch (ProviderSettingsException exception)
                    {
                        return Failure(exception);
                    }
                })
            .WithMetadata(new RequiredScope("admin"));

        app.MapPatch(
                "/api/settings/providers/{providerId}",
                async (
                    string providerId,
                    HttpRequest http,
                    HttpContext context,
                    CancellationToken cancellationToken) =>
                {
                    if (string.IsNullOrWhiteSpace(providerId))
                    {
                        return BadProviderId();
                    }

                    // Read the body here for the same reason as verify: an absent
                    // body must answer 400, not the 404 that binding produces.
                    ProviderUpdateRequestDto request;
                    if (HasBody(http))
                    {
                        if (!http.HasJsonContentType())
                        {
                            return NotJson();
                        }

                        try
                        {
                            request = await http.ReadFromJsonAsync<ProviderUpdateRequestDto>(
                                    cancellationToken)
                                ?? new ProviderUpdateRequestDto();
                        }
                        catch (Exception exception) when (IsBadBody(exception))
                        {
                            return BadBody("provider update request");
                        }
                    }
                    else
                    {
                        request = new ProviderUpdateRequestDto();
                    }

                    if (UnknownField(request.Additional) is { } unknown)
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
                        using var delegation = HostDelegationContext.Use(context);
                        var updated = await service.UpdateAsync(
                            providerId,
                            request,
                            cancellationToken);
                        AuditEndpointSupport.Record(
                            context,
                            audit,
                            "provider.updated",
                            "credentials",
                            "update",
                            "success",
                            "info",
                            "provider",
                            providerId,
                            new
                            {
                                providerId,
                                enabled = updated.Enabled,
                                verified = updated.Verified,
                                baseUrlChanged = request.BaseUrl is not null,
                                restartRequired = updated.RestartRequired,
                            });
                        return Results.Ok(updated);
                    }
                    catch (ProviderSettingsException exception)
                    {
                        return Failure(exception);
                    }
                })
            .WithMetadata(new RequiredScope("admin"));

        app.MapGet(
                "/api/settings/providers/{providerId}/models",
                async (string providerId, CancellationToken cancellationToken) =>
                {
                    if (string.IsNullOrWhiteSpace(providerId))
                    {
                        return BadProviderId();
                    }

                    try
                    {
                        return Results.Ok(await service.ListModelsAsync(
                            providerId,
                            cancellationToken));
                    }
                    catch (ProviderSettingsException exception)
                    {
                        return Failure(exception);
                    }
                })
            .WithMetadata(new RequiredScope("read"));

        app.MapGet(
                "/api/settings/models",
                async (CancellationToken cancellationToken) =>
                {
                    try
                    {
                        return Results.Ok(await service.ListRuntimeModelsAsync(
                            cancellationToken));
                    }
                    catch (ProviderSettingsException exception)
                    {
                        return Failure(exception);
                    }
                })
            .WithMetadata(new RequiredScope("read"));

        app.MapPost(
                "/api/settings/providers/{providerId}/models/{modelId}/load",
                async (
                    string providerId,
                    string modelId,
                    HttpContext context,
                    CancellationToken cancellationToken) =>
                {
                    if (string.IsNullOrWhiteSpace(providerId))
                    {
                        return BadProviderId();
                    }

                    if (string.IsNullOrWhiteSpace(modelId))
                    {
                        return BadModelId();
                    }

                    if (audit is not null
                        && AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                    {
                        return unavailable;
                    }

                    try
                    {
                        using var delegation = HostDelegationContext.Use(context);
                        var model = await service.LoadModelAsync(
                            providerId,
                            modelId,
                            cancellationToken);
                        AuditEndpointSupport.Record(
                            context,
                            audit,
                            "provider.model.loaded",
                            "credentials",
                            "load_model",
                            "success",
                            "info",
                            "model",
                            $"{providerId}/{modelId}",
                            new
                            {
                                providerId,
                                modelId,
                                state = model.State,
                            });
                        return Results.Ok(model);
                    }
                    catch (ProviderSettingsException exception)
                    {
                        return Failure(exception);
                    }
                })
            .WithMetadata(new RequiredScope("admin"));

        app.MapPost(
                "/api/settings/providers/{providerId}/models/{modelId}/unload",
                async (
                    string providerId,
                    string modelId,
                    HttpContext context,
                    CancellationToken cancellationToken) =>
                {
                    if (string.IsNullOrWhiteSpace(providerId))
                    {
                        return BadProviderId();
                    }

                    if (string.IsNullOrWhiteSpace(modelId))
                    {
                        return BadModelId();
                    }

                    if (audit is not null
                        && AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                    {
                        return unavailable;
                    }

                    try
                    {
                        using var delegation = HostDelegationContext.Use(context);
                        var model = await service.UnloadModelAsync(
                            providerId,
                            modelId,
                            cancellationToken);
                        AuditEndpointSupport.Record(
                            context,
                            audit,
                            "provider.model.unloaded",
                            "credentials",
                            "unload_model",
                            "success",
                            "info",
                            "model",
                            $"{providerId}/{modelId}",
                            new
                            {
                                providerId,
                                modelId,
                                state = model.State,
                            });
                        return Results.Ok(model);
                    }
                    catch (ProviderSettingsException exception)
                    {
                        return Failure(exception);
                    }
                })
            .WithMetadata(new RequiredScope("admin"));
    }

    private static bool HasBody(HttpRequest request) =>
        request.ContentLength is > 0
        || (request.ContentLength is null && request.HasJsonContentType());

    private static bool IsBadBody(Exception exception) =>
        exception is System.Text.Json.JsonException
            or NotSupportedException
            or InvalidOperationException;

    private static IResult NotJson() =>
        Results.BadRequest(new WorkflowErrorResponseDto(
            "The body must be JSON.", []));

    private static IResult BadBody(string what) =>
        Results.BadRequest(new WorkflowErrorResponseDto(
            $"The body is not a valid {what}.", []));

    private static IResult BadProviderId() =>
        Results.BadRequest(new WorkflowErrorResponseDto(
            "The provider id must not be blank.", []));

    private static IResult BadModelId() =>
        Results.BadRequest(new WorkflowErrorResponseDto(
            "The model id must not be blank.", []));

    private static IResult? UnknownField(Dictionary<string, System.Text.Json.JsonElement>? additional) =>
        additional is { Count: > 0 } extra
            ? Results.BadRequest(new WorkflowErrorResponseDto(
                $"Unknown field '{extra.Keys.First()}'.", []))
            : null;

    private static IResult Failure(ProviderSettingsException exception)
    {
        var error = new WorkflowErrorResponseDto(exception.Message, []);
        return exception.StatusCode switch
        {
            404 => Results.NotFound(error),
            409 => Results.Conflict(error),
            400 or 422 => Results.BadRequest(error),
            403 => Results.Json(error, statusCode: StatusCodes.Status403Forbidden),
            503 => Results.Json(
                error,
                statusCode: StatusCodes.Status503ServiceUnavailable),
            504 => Results.Json(
                error,
                statusCode: StatusCodes.Status504GatewayTimeout),
            _ => Results.Json(error, statusCode: StatusCodes.Status502BadGateway),
        };
    }
}
