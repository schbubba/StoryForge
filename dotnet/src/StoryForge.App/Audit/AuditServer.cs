using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StoryForge.App.Security;

namespace StoryForge.App.Audit;

internal sealed record AuditServerTokenSet(
    string ProducerToken,
    string ReaderToken,
    string ExporterToken,
    string AdminToken,
    string RuntimeProducerToken,
    string RuntimeTokenFile,
    string DiscoveryFile);

/// <summary>
/// Optional authenticated HTTPS listener for remote runtimes. It reuses the
/// host TLS certificate, requires the runtime producer token and rejects
/// browser-origin or unexpected Host headers.
/// </summary>
internal sealed record AuditRemoteListener(
    Uri PublicBaseAddress,
    IPAddress BindAddress,
    int Port,
    X509Certificate2 Certificate);

internal sealed class AuditServerHandle : IAsyncDisposable
{
    private readonly WebApplication _app;

    internal AuditServerHandle(
        WebApplication app,
        Uri baseAddress,
        AuditService service,
        AuditServerTokenSet tokens,
        Uri? remoteBaseAddress = null)
    {
        _app = app;
        BaseAddress = baseAddress;
        Service = service;
        Tokens = tokens;
        RemoteBaseAddress = remoteBaseAddress;
    }

    public Uri BaseAddress { get; }

    /// <summary>Public HTTPS audit base URL when the remote listener is enabled.</summary>
    public Uri? RemoteBaseAddress { get; }

    internal AuditService Service { get; }

    internal AuditServerTokenSet Tokens { get; }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync().ConfigureAwait(false);
        await _app.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>
/// Dedicated audit API on a loopback listener. It runs as an independently
/// isolated component in the host process in the initial local deployment; the
/// interface and database are separate so it can move to its own process later.
/// </summary>
internal static partial class AuditServer
{
    private static readonly JsonSerializerOptions Json = AuditContract.Json;

    public static Task<AuditServerHandle> StartAsync(
        string dataDirectory,
        CancellationToken cancellationToken = default) =>
        StartAsync(dataDirectory, remote: null, cancellationToken);

    public static async Task<AuditServerHandle> StartAsync(
        string dataDirectory,
        AuditRemoteListener? remote,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        if (remote is not null)
        {
            ArgumentNullException.ThrowIfNull(remote.PublicBaseAddress);
            ArgumentNullException.ThrowIfNull(remote.Certificate);
            if (remote.PublicBaseAddress.Scheme != Uri.UriSchemeHttps)
            {
                throw new ArgumentException(
                    "The remote audit URL must use https.",
                    nameof(remote));
            }

            if (remote.Port is < 1 or > 65535)
            {
                throw new ArgumentException(
                    "The remote audit listener port must be between 1 and 65535.",
                    nameof(remote));
            }
        }

        Directory.CreateDirectory(dataDirectory);
        var databasePath = Path.Combine(dataDirectory, "audit.db");
        var store = new AuditStore(databasePath);
        HostPermissions.RestrictFile(databasePath);
        var service = new AuditService(store);
        var tokenStore = new AuditTokenStore(databasePath);

        foreach (var name in new[]
                 {
                     "storyforge-host",
                     "host-reader",
                     "host-exporter",
                     "host-admin",
                 })
        {
            tokenStore.RevokeByName(name);
        }

        var producer = tokenStore.Create("storyforge-host", "producer");
        var reader = tokenStore.Create("host-reader", "reader");
        var exporter = tokenStore.Create("host-exporter", "exporter");
        var admin = tokenStore.Create("host-admin", "admin");
        var runtime = EnsureRuntimeProducer(tokenStore, dataDirectory);

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = Array.Empty<string>(),
            ApplicationName = typeof(AuditServer).Assembly.GetName().Name,
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Limits.MaxRequestBodySize = 1024 * 1024;
            kestrel.Listen(IPAddress.Loopback, 0);
            if (remote is not null)
            {
                kestrel.Listen(
                    remote.BindAddress,
                    remote.Port,
                    listen => listen.UseHttps(remote.Certificate));
            }
        });
        var app = builder.Build();

        app.Use(async (context, next) =>
        {
            var remoteRequest = remote is not null
                && context.Connection.LocalPort == remote.Port;
            var hostAllowed = remoteRequest
                ? IsConfiguredRemoteHost(
                    context.Request.Host.Value,
                    remote!.PublicBaseAddress)
                : IsLoopbackHost(context.Request.Host.Value);
            if (!hostAllowed)
            {
                await WriteError(
                        context,
                        400,
                        "invalid_host",
                        remoteRequest
                            ? "The audit API accepts only the configured remote Host header."
                            : "The audit API accepts only a loopback Host header.")
                    .ConfigureAwait(false);
                return;
            }

            if (!string.IsNullOrEmpty(context.Request.Headers.Origin.ToString()))
            {
                await WriteError(
                        context,
                        403,
                        "cross_origin",
                        "The audit API does not accept browser cross-origin requests.")
                    .ConfigureAwait(false);
                return;
            }

            if (remoteRequest && !IsRemoteRouteAllowed(context.Request))
            {
                await WriteError(
                        context,
                        404,
                        "not_found",
                        "The remote audit listener accepts only event submission and health checks.")
                    .ConfigureAwait(false);
                return;
            }

            await next(context).ConfigureAwait(false);
        });

        app.MapGet("/v1/health", () => Results.Ok(new
        {
            status = "healthy",
            service = AuditContract.ServiceName,
            contract = AuditContract.Contract,
            schemaVersion = AuditContract.SchemaVersion,
        }));

        app.MapPost("/v1/events/preflight", async (HttpContext context) =>
        {
            var auth = await AuthorizeAsync(
                    context,
                    tokenStore,
                    service,
                    ["producer", "admin"])
                .ConfigureAwait(false);
            if (auth.Error is not null)
            {
                return auth.Error;
            }

            AuditEventSubmission? submission;
            try
            {
                submission = await JsonSerializer.DeserializeAsync<AuditEventSubmission>(
                        context.Request.Body,
                        Json,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (JsonException)
            {
                return Error(400, "invalid_json", "The event body is not valid JSON.");
            }

            if (submission is null)
            {
                return Error(400, "invalid_json", "An event body is required.");
            }

            try
            {
                service.Validate(submission, auth.Identity!.Name);
                return Results.NoContent();
            }
            catch (AuditRequestException exception)
            {
                return Error(exception.StatusCode, exception.Code, exception.Message);
            }
            catch (AuditUnavailableException)
            {
                return Error(503, "audit_unavailable", "The audit store is not available.");
            }
        });

        app.MapPost("/v1/events", async (HttpContext context) =>
        {
            var auth = await AuthorizeAsync(
                    context,
                    tokenStore,
                    service,
                    ["producer", "admin"])
                .ConfigureAwait(false);
            if (auth.Error is not null)
            {
                return auth.Error;
            }

            var identity = auth.Identity!;

            AuditEventSubmission? submission;
            try
            {
                submission = await JsonSerializer.DeserializeAsync<AuditEventSubmission>(
                        context.Request.Body,
                        Json,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (JsonException)
            {
                return Error(400, "invalid_json", "The event body is not valid JSON.");
            }

            if (submission is null)
            {
                return Error(400, "invalid_json", "An event body is required.");
            }

            try
            {
                var record = service.Record(submission, identity.Name, out var duplicate);
                return Results.Json(
                    record,
                    Json,
                    statusCode: duplicate ? 200 : 201);
            }
            catch (AuditRequestException exception)
            {
                return Error(exception.StatusCode, exception.Code, exception.Message);
            }
            catch (AuditUnavailableException)
            {
                return Error(503, "audit_unavailable", "The audit store is not available.");
            }
        });

        app.MapGet("/v1/events", async (HttpContext context) =>
        {
            var auth = await AuthorizeAsync(
                    context,
                    tokenStore,
                    service,
                    ["reader", "exporter", "admin"])
                .ConfigureAwait(false);
            if (auth.Error is not null)
            {
                return auth.Error;
            }

            var identity = auth.Identity!;

            if (!TryParseQuery(context.Request.Query, 50, 200, out var query, out var error))
            {
                return Error(400, "invalid_query", error!);
            }

            try
            {
                var response = service.Query(query!);
                RecordAccess(
                    service,
                    context,
                    identity,
                    "audit.query",
                    "data_access",
                    "query",
                    new
                    {
                        filters = AuditQueryParser.Filters(query!),
                        returned = response.Count,
                    });
                return Results.Json(response, Json);
            }
            catch (AuditUnavailableException)
            {
                return Error(503, "audit_unavailable", "The audit store is not available.");
            }
        });

        app.MapGet("/v1/events/{eventId}", async (HttpContext context, string eventId) =>
        {
            var auth = await AuthorizeAsync(
                    context,
                    tokenStore,
                    service,
                    ["reader", "exporter", "admin"])
                .ConfigureAwait(false);
            if (auth.Error is not null)
            {
                return auth.Error;
            }

            var identity = auth.Identity!;

            try
            {
                var record = service.Get(eventId);
                if (record is null)
                {
                    return Error(404, "not_found", "The audit event was not found.");
                }

                RecordAccess(
                    service,
                    context,
                    identity,
                    "audit.read",
                    "data_access",
                    "read",
                    new { eventId });
                return Results.Json(record, Json);
            }
            catch (AuditUnavailableException)
            {
                return Error(503, "audit_unavailable", "The audit store is not available.");
            }
        });

        app.MapGet("/v1/export", async (HttpContext context) =>
        {
            var auth = await AuthorizeAsync(
                    context,
                    tokenStore,
                    service,
                    ["exporter", "admin"])
                .ConfigureAwait(false);
            if (auth.Error is not null)
            {
                return auth.Error;
            }

            var identity = auth.Identity!;

            if (!TryParseQuery(context.Request.Query, 10000, 10000, out var query, out var error))
            {
                return Error(400, "invalid_query", error!);
            }

            try
            {
                var rows = service.Export(query!, 10000);
                var builder = new StringBuilder();
                foreach (var row in rows)
                {
                    builder.Append(JsonSerializer.Serialize(row, Json)).Append('\n');
                }

                RecordAccess(
                    service,
                    context,
                    identity,
                    "audit.export",
                    "data_access",
                    "export",
                    new
                    {
                        filters = AuditQueryParser.Filters(query!),
                        exported = rows.Count,
                    });
                return Results.File(
                    Encoding.UTF8.GetBytes(builder.ToString()),
                    "application/x-ndjson",
                    $"audit-{DateTimeOffset.UtcNow:yyyyMMddTHHmmssZ}.ndjson");
            }
            catch (AuditUnavailableException)
            {
                return Error(503, "audit_unavailable", "The audit store is not available.");
            }
        });

        app.MapGet("/v1/integrity", async (HttpContext context) =>
        {
            var auth = await AuthorizeAsync(
                    context,
                    tokenStore,
                    service,
                    ["reader", "exporter", "admin"])
                .ConfigureAwait(false);
            if (auth.Error is not null)
            {
                return auth.Error;
            }

            var identity = auth.Identity!;

            try
            {
                var report = service.VerifyIntegrity();
                RecordAccess(
                    service,
                    context,
                    identity,
                    "audit.integrity.verified",
                    "system",
                    "verify",
                    new
                    {
                        valid = report.Valid,
                        eventsChecked = report.EventsChecked,
                    });
                return Results.Json(report, Json);
            }
            catch (AuditUnavailableException)
            {
                return Error(503, "audit_unavailable", "The audit store is not available.");
            }
        });

        app.MapPost("/v1/retention/purge", async (HttpContext context) =>
        {
            var auth = await AuthorizeAsync(
                    context,
                    tokenStore,
                    service,
                    ["admin"])
                .ConfigureAwait(false);
            if (auth.Error is not null)
            {
                return auth.Error;
            }

            var identity = auth.Identity!;

            AuditRetentionRequest? request;
            try
            {
                request = await JsonSerializer.DeserializeAsync<AuditRetentionRequest>(
                        context.Request.Body,
                        Json,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (JsonException)
            {
                return Error(400, "invalid_json", "The retention body is not valid JSON.");
            }

            if (request is null)
            {
                return Error(400, "invalid_json", "A retention body is required.");
            }

            try
            {
                var result = service.PurgeBefore(request.Before, identity.Name, identity.Name);
                return Results.Json(result, Json);
            }
            catch (AuditRequestException exception)
            {
                return Error(exception.StatusCode, exception.Code, exception.Message);
            }
            catch (AuditUnavailableException)
            {
                return Error(503, "audit_unavailable", "The audit store is not available.");
            }
        });

        await app.StartAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var address = BoundAddress(app);
            var tokenFile = WriteRuntimeTokenFile(dataDirectory, runtime);
            var discovery = WriteDiscoveryFile(
                dataDirectory,
                address,
                tokenFile,
                remote?.PublicBaseAddress);
            return new AuditServerHandle(
                app,
                address,
                service,
                new AuditServerTokenSet(
                    producer.Token,
                    reader.Token,
                    exporter.Token,
                    admin.Token,
                    runtime.Token,
                    tokenFile,
                    discovery),
                remote?.PublicBaseAddress);
        }
        catch
        {
            await app.StopAsync().ConfigureAwait(false);
            await app.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

}
