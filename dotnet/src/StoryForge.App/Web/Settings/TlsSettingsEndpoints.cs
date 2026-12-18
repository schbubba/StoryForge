using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web.Workflows;

namespace StoryForge.App.Web.Settings;

/// <summary>
/// Certificate routes. Status and the CA are readable; generate and import are
/// admin only. No route returns key material.
/// </summary>
internal static class TlsSettingsEndpoints
{
    public static void Map(
        WebApplication app,
        TlsSettingsService service,
        AuditTrail? audit = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(service);

        app.MapGet("/api/settings/tls", () => Results.Ok(service.Get()))
            .WithMetadata(new RequiredScope("read"));

        app.MapGet(
                "/api/settings/tls/ca",
                async () =>
                {
                    var path = service.CaPath;
                    if (path is null)
                    {
                        return NotFoundCa();
                    }

                    try
                    {
                        // Read the file, so an import that removes the CA between
                        // the check and the send answers 404 instead of 500.
                        var pem = await File.ReadAllBytesAsync(path);
                        return Results.File(
                            pem,
                            "application/x-pem-file",
                            "storyforge-ca.crt");
                    }
                    catch (IOException)
                    {
                        return NotFoundCa();
                    }
                    catch (UnauthorizedAccessException)
                    {
                        return NotFoundCa();
                    }
                })
            .WithMetadata(new RequiredScope("admin"));

        app.MapPost(
                "/api/settings/tls/generate",
                (HttpContext context) =>
                {
                    if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                    {
                        return unavailable;
                    }

                    try
                    {
                        var snapshot = service.Snapshot();
                        var status = service.Generate();
                        AuditEndpointSupport.Record(
                            context,
                            audit,
                            "security.certificate.generated",
                            "deployment",
                            "generate",
                            "success",
                            "warning",
                            "host_certificate",
                            status.Fingerprint,
                            new
                            {
                                subject = status.Subject,
                                fingerprint = status.Fingerprint,
                                restartRequired = status.RestartRequired,
                            },
                            rollback: () => service.Restore(snapshot));
                        return Results.Ok(status);
                    }
                    catch (InvalidOperationException exception)
                    {
                        return Results.Conflict(new WorkflowErrorResponseDto(
                            exception.Message,
                            []));
                    }
                })
            .WithMetadata(new RequiredScope("admin"));

        app.MapPost(
                "/api/settings/tls/import",
                (TlsImportRequestDto request, HttpContext context) =>
                {
                    if (UnknownField(request.Additional) is { } unknown)
                    {
                        return unknown;
                    }

                    if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                    {
                        return unavailable;
                    }

                    try
                    {
                        var snapshot = service.Snapshot();
                        var status = service.Import(request);
                        AuditEndpointSupport.Record(
                            context,
                            audit,
                            "security.certificate.imported",
                            "deployment",
                            "import",
                            "success",
                            "warning",
                            "host_certificate",
                            status.Fingerprint,
                            new
                            {
                                subject = status.Subject,
                                issuer = status.Issuer,
                                fingerprint = status.Fingerprint,
                                restartRequired = status.RestartRequired,
                            },
                            rollback: () => service.Restore(snapshot));
                        return Results.Ok(status);
                    }
                    catch (ArgumentException exception)
                    {
                        return Results.BadRequest(new WorkflowErrorResponseDto(
                            exception.Message,
                            []));
                    }
                })
            .WithMetadata(new RequiredScope("admin"));
    }

    private static IResult NotFoundCa() =>
        Results.NotFound(new WorkflowErrorResponseDto(
            "The host has no local CA certificate.",
            []));

    private static IResult? UnknownField(Dictionary<string, JsonElement>? additional) =>
        additional is { Count: > 0 } extra
            ? Results.BadRequest(new WorkflowErrorResponseDto(
                $"Unknown field '{extra.Keys.First()}'.",
                []))
            : null;
}
