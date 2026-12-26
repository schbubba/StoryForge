using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web.Artifacts;
using StoryForge.App.Web.Batches;
using StoryForge.App.Web.Calendar;
using StoryForge.App.Web.Connections;
using StoryForge.App.Web.Diagnostics;
using StoryForge.App.Web.Exports;
using StoryForge.App.Web.Logging;
using StoryForge.App.Web.Mcp;
using StoryForge.App.Web.Operations;
using StoryForge.App.Web.Projects;
using StoryForge.App.Web.Reporting;
using StoryForge.App.Web.Settings;
using StoryForge.App.Web.SystemApi;
using StoryForge.App.Web.Uploads;
using StoryForge.App.Web.Workflows;
using StoryForge.App.Workflows;
using StoryForge.Calendar;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Diagnostics;
using StoryForge.Core.Workflows;
using StoryForge.Operations;
using StoryForge.Reporting;

namespace StoryForge.App.Web;

/// <summary>Where the local workflow API listens and which packages it reads.</summary>
public sealed record WebCommandOptions
{
    /// <summary>Workflow package directory; relative paths resolve from the process directory.</summary>
    public string WorkflowsDirectory { get; init; } = "workflows";

    /// <summary>Bind address. LocalOwner mode accepts loopback only.</summary>
    public string Host { get; init; } = "127.0.0.1";

    /// <summary>Port to bind; zero asks the operating system for a free port.</summary>
    public int Port { get; init; } = 5180;

    /// <summary>Directory that holds the run database and the security database.</summary>
    public string DataDirectory { get; init; } = "data";

    /// <summary>
    /// Directory that holds the built UI. The host serves it at the root when
    /// it contains <c>index.html</c>; otherwise it serves the API only.
    /// </summary>
    public string UiDirectory { get; init; } = "ui/dist";

    /// <summary>LocalOwner by default; Network adds login, sessions and TLS.</summary>
    public SecurityMode Mode { get; init; } = SecurityMode.LocalOwner;

    internal bool HostSpecified { get; init; }

    internal bool PortSpecified { get; init; }

    internal bool ModeSpecified { get; init; }

    /// <summary>A PFX certificate for Network mode. Defaults to data/certs/host.pfx.</summary>
    public string? CertificatePath { get; init; }

    /// <summary>The PFX password, when the certificate was supplied in code.</summary>
    public string? CertificatePassword { get; init; }

    /// <summary>
    /// A 0600 file that holds the PFX password. The command line has no
    /// password option, so the secret never reaches the process list.
    /// </summary>
    public string? CertificatePasswordFile { get; init; }

    /// <summary>
    /// Remove the owner, additional users, organizations, roles, service
    /// identities, connections and credentials, then print a new setup token.
    /// Local mode only; project records, the run database and artifacts stay.
    /// </summary>
    public bool ResetOwner { get; init; }

    /// <summary>Create a local CA and leaf certificate for the bind address.</summary>
    public bool CreateCertificate { get; init; }

    /// <summary>Base address of the Python workflow runtime.</summary>
    public Uri InferenceBaseAddress { get; init; } = new("http://127.0.0.1:8080");

    /// <summary>Least-privilege inference/step bearer token for the runtime.</summary>
    public string? BearerToken { get; init; }

    /// <summary>
    /// Optional admin bearer token for runtime settings, diagnostics and connection
    /// verification routes. Unset falls back to <see cref="BearerToken"/>.
    /// </summary>
    public string? AdminBearerToken { get; init; }

    /// <summary>
    /// Optional public HTTPS audit base URL for remote runtimes, for example
    /// <c>https://host.example:5181/v1/</c>. Unset keeps the audit API loopback-only.
    /// </summary>
    public string? AuditRemoteUrl { get; init; }

    internal string? RuntimeAdminToken =>
        string.IsNullOrWhiteSpace(AdminBearerToken) ? BearerToken : AdminBearerToken;

    /// <summary>
    /// Upper bound for one step execution. A QA judgment runs to a deadline
    /// 250 ms inside it (half of it at or below 500 ms).
    /// </summary>
    public TimeSpan InferenceTimeout { get; init; } = TimeSpan.FromMinutes(20);

    /// <summary>
    /// Transport for the provider settings routes. Tests supply one; production
    /// builds one from <see cref="InferenceBaseAddress"/> and the bearer token.
    /// </summary>
    internal HttpClient? RuntimeHttpClient { get; init; }

    /// <summary>Bound for one provider settings call; tests shorten it.</summary>
    internal TimeSpan? ProviderTimeout { get; init; }

    /// <summary>Loopback MCP adapter bridge supplied by a test or an external supervisor.</summary>
    internal string? McpBridgeBaseAddress { get; init; }

    internal string? McpBridgeSecret { get; init; }

    /// <summary>Python runtime used to start the loopback MCP adapter bridge.</summary>
    internal string? McpPythonPath { get; init; }

    internal long McpMaxRequestBodyBytes { get; init; } = 1024 * 1024;

    internal int McpRateLimitPerMinute { get; init; } = 120;

    /// <summary>General host API rate limit settings for this server.</summary>
    public HostRateLimitOptions RateLimit { get; init; } = new();

    /// <summary>
    /// Google Calendar connection and sync settings. Disabled by default;
    /// two-way sync is separately gated and off by default.
    /// </summary>
    public CalendarGoogleOptions GoogleCalendar { get; init; } = new();

    /// <summary>Optional full-instance backup policy for this server.</summary>
    internal BackupPolicy BackupPolicy { get; init; } = new();

    internal TimeSpan McpRequestTimeout { get; init; } = TimeSpan.FromSeconds(60);

    internal bool McpAutoStartBridge { get; init; } = true;

    /// <summary>
    /// Parses <c>web [--workflows &lt;dir&gt;] [--data &lt;dir&gt;] [--ui &lt;dir&gt;]
    /// [--mode local|network] [--host &lt;addr&gt;] [--port &lt;n&gt;]
    /// [--cert &lt;pfx&gt;] [--cert-password-file &lt;path&gt;] [--create-cert]
    /// [--reset-owner] [--google-calendar] [--google-calendar-two-way]
    /// [--google-calendar-client-id &lt;id&gt;]
    /// [--google-calendar-redirect-uri &lt;uri&gt;]</c>.
    /// </summary>
    public static WebCommandOptions Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var options = new WebCommandOptions();
        for (var index = 0; index < args.Count; index++)
        {
            var argument = args[index];
            var value = index + 1 < args.Count ? args[index + 1] : null;
            switch (argument)
            {
                case "--workflows":
                    options = options with
                    {
                        WorkflowsDirectory = RequireValue(argument, value),
                    };
                    index++;
                    break;
                case "--host":
                    options = options with
                    {
                        Host = RequireValue(argument, value),
                        HostSpecified = true,
                    };
                    index++;
                    break;
                case "--port":
                    if (!NumericArguments.TryParseInteger(
                            RequireValue(argument, value), out var port)
                        || port is < 0 or > 65535)
                    {
                        throw new ArgumentException("--port must be between 0 and 65535.");
                    }

                    options = options with { Port = port, PortSpecified = true };
                    index++;
                    break;
                case "--data":
                    options = options with
                    {
                        DataDirectory = RequireValue(argument, value),
                    };
                    index++;
                    break;
                case "--ui":
                    options = options with
                    {
                        UiDirectory = RequireValue(argument, value),
                    };
                    index++;
                    break;
                case "--mode":
                    options = options with
                    {
                        Mode = ParseMode(RequireValue(argument, value)),
                        ModeSpecified = true,
                    };
                    index++;
                    break;
                case "--cert":
                    options = options with
                    {
                        CertificatePath = RequireValue(argument, value),
                    };
                    index++;
                    break;
                case "--cert-password-file":
                    options = options with
                    {
                        CertificatePasswordFile = RequireValue(argument, value),
                    };
                    index++;
                    break;
                case "--create-cert":
                    options = options with { CreateCertificate = true };
                    break;
                case "--reset-owner":
                    options = options with { ResetOwner = true };
                    break;
                case "--google-calendar":
                    options = options with
                    {
                        GoogleCalendar = options.GoogleCalendar with { Enabled = true },
                    };
                    break;
                case "--google-calendar-two-way":
                    options = options with
                    {
                        GoogleCalendar = options.GoogleCalendar with
                        {
                            TwoWayEnabled = true,
                        },
                    };
                    break;
                case "--google-calendar-client-id":
                    options = options with
                    {
                        GoogleCalendar = options.GoogleCalendar with
                        {
                            ClientId = RequireValue(argument, value),
                        },
                    };
                    index++;
                    break;
                case "--google-calendar-redirect-uri":
                    options = options with
                    {
                        GoogleCalendar = options.GoogleCalendar with
                        {
                            RedirectUri = RequireValue(argument, value),
                        },
                    };
                    index++;
                    break;
                default:
                    throw new ArgumentException($"Unknown web option '{argument}'.");
            }
        }

        return options;
    }

    private static SecurityMode ParseMode(string value) =>
        value.ToLowerInvariant() switch
        {
            "local" or "localowner" => SecurityMode.LocalOwner,
            "network" => SecurityMode.Network,
            _ => throw new ArgumentException("--mode must be 'local' or 'network'."),
        };

    private static string RequireValue(string argument, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"{argument} requires a value.");
        }

        return value;
    }
}

/// <summary>A running server; dispose to stop it.</summary>
public sealed class WebServerHandle : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly AuditServerHandle? _audit;
    private readonly McpBridgeRuntime? _mcpBridge;

    internal WebServerHandle(
        WebApplication app,
        Uri baseAddress,
        string? uiRoot,
        string? setupToken,
        string? setupTokenFile,
        string? fingerprint,
        SecurityMode mode,
        AuditServerHandle? audit = null,
        McpBridgeRuntime? mcpBridge = null,
        bool bindsAllInterfaces = false)
    {
        _app = app;
        _audit = audit;
        _mcpBridge = mcpBridge;
        BaseAddress = baseAddress;
        UiRoot = uiRoot;
        SetupToken = setupToken;
        SetupTokenFile = setupTokenFile;
        Fingerprint = fingerprint;
        Mode = mode;
        BindsAllInterfaces = bindsAllInterfaces;
    }

    internal WebApplication App => _app;

    internal AuditServerHandle? Audit => _audit;

    public Uri BaseAddress { get; }

    /// <summary>Loopback address of the isolated audit API, when it runs.</summary>
    public Uri? AuditBaseAddress => _audit?.BaseAddress;

    /// <summary>Public HTTPS audit base URL when the remote audit listener is enabled.</summary>
    public Uri? AuditRemoteBaseAddress => _audit?.RemoteBaseAddress;

    /// <summary>True when Network mode listens on every interface.</summary>
    public bool BindsAllInterfaces { get; }

    /// <summary>Absolute UI directory served at the root, or null when no build is present.</summary>
    public string? UiRoot { get; }

    /// <summary>The one-time setup token, or null when an owner exists.</summary>
    public string? SetupToken { get; }

    /// <summary>
    /// The owner-only file that holds the setup token when stdout is redirected,
    /// or null when the token went to the terminal or no owner is needed.
    /// </summary>
    public string? SetupTokenFile { get; }

    /// <summary>The leaf certificate SHA-256 fingerprint in Network mode.</summary>
    public string? Fingerprint { get; }

    public SecurityMode Mode { get; }

    public HttpClient CreateClient()
    {
        var handler = new HttpClientHandler();
        if (Mode == SecurityMode.Network && Fingerprint is not null)
        {
            handler.ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null
                && string.Equals(
                    TlsCertificate.Fingerprint(new X509Certificate2(certificate)),
                    Fingerprint,
                    StringComparison.Ordinal);
        }

        return new HttpClient(handler) { BaseAddress = BaseAddress };
    }

    /// <summary>
    /// Completes when the host stops, for example on SIGTERM. The console
    /// lifetime stops the application, so the command must wait for this rather
    /// than for a token that only Ctrl+C cancels.
    /// </summary>
    public Task WaitForShutdownAsync(CancellationToken cancellationToken = default) =>
        ((IHost)_app).WaitForShutdownAsync(cancellationToken);

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync().ConfigureAwait(false);
        if (_audit is not null)
        {
            await _audit.DisposeAsync().ConfigureAwait(false);
        }

        await _app.DisposeAsync().ConfigureAwait(false);
        _mcpBridge?.Dispose();
    }
}

/// <summary>
/// Serves the workflow API on one address. LocalOwner is loopback only and has
/// no login. Network adds TLS, an owner login, sessions, CSRF and pairing.
/// </summary>
public sealed class WebCommand
{
    /// <summary>File name of the separate business operations store.</summary>
    internal const string OperationsDatabaseFileName = "operations.db";

    /// <summary>File name of the separate platform calendar store.</summary>
    internal const string CalendarDatabaseFileName = "calendar.db";

    /// <summary>Starts the server and blocks until cancellation or shutdown.</summary>
    public async Task<int> RunAsync(
        WebCommandOptions options,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(output);

        if (options.ResetOwner)
        {
            return await ResetOwnerAsync(
                    options,
                    output,
                    Console.IsOutputRedirected)
                .ConfigureAwait(false);
        }

        await using var server = await StartAsync(options, cancellationToken)
            .ConfigureAwait(false);
        var uiStatus = UiHosting.Describe(server.UiRoot, options.UiDirectory);
        await output
            .WriteLineAsync(
                $"web: {server.BaseAddress} (mode: {server.Mode}, "
                + $"workflows: {options.WorkflowsDirectory}, "
                + $"data: {options.DataDirectory}, ui: {uiStatus})")
            .ConfigureAwait(false);
        var bindWarning = AllInterfacesBindWarning(
            server.Mode,
            server.BindsAllInterfaces);
        if (bindWarning is not null)
        {
            await output.WriteLineAsync(bindWarning).ConfigureAwait(false);
        }

        if (server.SetupToken is not null)
        {
            await output
                .WriteLineAsync(SetupMessage(server.SetupToken, server.SetupTokenFile))
                .ConfigureAwait(false);
        }

        if (server.Fingerprint is not null)
        {
            await output
                .WriteLineAsync($"certificate fingerprint: {server.Fingerprint}")
                .ConfigureAwait(false);
        }

        await output.WriteLineAsync("Press Ctrl+C to stop.").ConfigureAwait(false);

        try
        {
            await server.WaitForShutdownAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown from Ctrl+C.
        }

        return 0;
    }

    /// <summary>
    /// Local recovery without a server: remove the owner, additional users,
    /// organizations, roles, service identities, connections and all owner,
    /// user, service-identity, API-token, session and pairing credentials, then
    /// print a setup token. Operations and calendar data is removed with the
    /// organizations. Project records, runs, artifacts and local owner
    /// preferences stay.
    /// </summary>
    internal static async Task<int> ResetOwnerAsync(
        WebCommandOptions options,
        TextWriter output,
        bool outputRedirected)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(output);
        if (options.Mode != SecurityMode.LocalOwner || !IsLoopback(options.Host))
        {
            throw new ArgumentException(
                "--reset-owner is local only. Stop Network mode and run it again "
                + "in local mode.",
                nameof(options));
        }

        HostPermissions.RestrictDirectory(options.DataDirectory);
        var security = new SecurityService(
            SecurityMode.LocalOwner,
            options.DataDirectory,
            options.Host,
            certificatePath: null,
            certificatePassword: null,
            createCertificate: false);
        security.ResetOwner();
        HostPermissions.RestrictFile(security.Store.DatabasePath);
        var operationsPath = Path.Combine(options.DataDirectory, "operations.db");
        if (File.Exists(operationsPath))
        {
            var operations = new OperationsStore(operationsPath);
            operations.PurgeAllData();
            HostPermissions.RestrictFile(operations.DatabasePath);
        }

        var calendarPath = Path.Combine(options.DataDirectory, CalendarDatabaseFileName);
        if (File.Exists(calendarPath))
        {
            var calendar = new CalendarStore(calendarPath);
            calendar.PurgeAllData();
            HostPermissions.RestrictFile(calendar.DatabasePath);
        }

        var setupTokenFile = security.PrepareSetupToken(
            options.DataDirectory,
            outputRedirected);

        await output
            .WriteLineAsync(
                "owner reset: owner, additional users, organizations, roles, "
                + "service identities, connections, credentials, operations data, "
                + "calendar data removed; project records, runs, artifacts and local owner "
                + "preferences kept. Start the host again to set up.")
            .ConfigureAwait(false);
        await output
            .WriteLineAsync(SetupMessage(security.SetupToken, setupTokenFile))
            .ConfigureAwait(false);
        return 0;
    }

    /// <summary>
    /// Starts a server. Tests pass port zero; the returned handle exposes the
    /// actual address, the setup token and the certificate fingerprint.
    /// </summary>
    public async Task<WebServerHandle> StartAsync(
        WebCommandOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.GoogleCalendar.Validate();
        if (options.Mode == SecurityMode.LocalOwner && !IsLoopback(options.Host))
        {
            throw new ArgumentException(
                "LocalOwner mode has no authentication and must bind to a loopback host. "
                + "Use --mode network for a LAN address.",
                nameof(options));
        }

        // The data folder holds the owner password hash, sessions, token hashes
        // and the provider key cache. Create it private before anything is written.
        HostPermissions.RestrictDirectory(options.DataDirectory);
        var capabilityIssuer = CapabilityTokenIssuer.Ensure(options.DataDirectory);
        var securityStore = new SecurityStore(
            Path.Combine(options.DataDirectory, "app.db"));
        var saved = HostSettingsService.LoadSaved(
            options.DataDirectory,
            securityStore.HasOwner(),
            File.Exists(
                options.CertificatePath
                    ?? HostSettingsService.DefaultCertificatePath(options.DataDirectory)));
        var mode = saved is not null && !options.ModeSpecified
            ? saved.SecurityMode == "network"
                ? SecurityMode.Network
                : SecurityMode.LocalOwner
            : options.Mode;
        var host = saved is not null && !options.HostSpecified
            ? saved.Host
            : options.Host;
        var port = saved is not null && !options.PortSpecified
            ? saved.Port
            : options.Port;
        var address = ParseAddress(host);
        var maxJsonBodyBytes = saved?.MaxJsonBodyBytes
            ?? HostSettingsService.MaxJsonBodyBytes;
        var maxUploadBytes = saved?.MaxUploadBytes
            ?? HostSettingsService.MaxUploadBytes;
        var auditTrail = new AuditTrail(null, options.DataDirectory);
        var security = new SecurityService(
            mode,
            options.DataDirectory,
            host,
            options.CertificatePath,
            ResolveCertificatePassword(options),
            options.CreateCertificate,
            auditTrail);
        var auditRemote = ResolveAuditRemoteListener(
            options.AuditRemoteUrl,
            security.Mode,
            address,
            port,
            security.Certificate);
        HostPermissions.RestrictFile(security.Store.DatabasePath);

        // A redirected stdout is a log file. Never put the setup token there.
        var setupTokenFile = security.PrepareSetupToken(
            options.DataDirectory,
            Console.IsOutputRedirected);

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = Array.Empty<string>(),
            ApplicationName = typeof(WebCommand).Assembly.GetName().Name,
            // The working directory is not a trusted content root: a package
            // directory can contain its own appsettings.json.
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Logging.ClearProviders();
        // The diagnostics bundle reads this file, so a host started by hand or
        // by a service manager still carries logs.
        builder.Logging.AddProvider(
            new HostLogFileProvider(Path.Combine(options.DataDirectory, "logs")));
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Limits.MaxRequestBodySize = maxUploadBytes;
            if (security.Mode == SecurityMode.Network)
            {
                kestrel.Listen(
                    address,
                    port,
                    listen => listen.UseHttps(security.Certificate!));
            }
            else
            {
                kestrel.Listen(address, port);
            }
        });

        var app = builder.Build();
        WorkflowDraftMigration.MigrateLegacyDrafts(
            options.DataDirectory,
            app.Services.GetService<ILoggerFactory>()?.CreateLogger("WorkflowDraftMigration"));
        var rateLimiter = new HostApiRateLimiter(
            options.RateLimit,
            auditTrail,
            app.Services.GetService<ILoggerFactory>()?.CreateLogger("StoryForge.Host.RateLimit"));
        SystemEndpoints.UseRequestId(app);
        app.Use(async (context, next) =>
        {
            try
            {
                await next(context).ConfigureAwait(false);
            }
            catch (AuditUnavailableException)
            {
                if (context.Response.HasStarted)
                {
                    throw;
                }

                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await context.Response.WriteAsJsonAsync(new WorkflowErrorResponseDto(
                        "The audit store is not available; the security-sensitive operation was refused.",
                        []))
                    .ConfigureAwait(false);
            }
        });
        app.Use(async (context, next) =>
        {
            if (!string.Equals(
                    context.Request.Path.Value,
                    "/mcp",
                    StringComparison.OrdinalIgnoreCase)
                && context.Request.ContentType?.StartsWith(
                    "application/json",
                    StringComparison.OrdinalIgnoreCase) == true)
            {
                if (context.Request.ContentLength > maxJsonBodyBytes)
                {
                    await RejectJsonBodyAsync(context, maxJsonBodyBytes)
                        .ConfigureAwait(false);
                    return;
                }

                // A chunked request has no Content-Length. Read it up to the
                // limit and replay the bytes to the handler when they fit.
                if (context.Request.ContentLength is null)
                {
                    var body = await ReadJsonBodyAsync(
                            context.Request,
                            maxJsonBodyBytes)
                        .ConfigureAwait(false);
                    if (body is null)
                    {
                        await RejectJsonBodyAsync(context, maxJsonBodyBytes)
                            .ConfigureAwait(false);
                        return;
                    }

                    context.Request.Body = new MemoryStream(body);
                    context.Request.ContentLength = body.Length;
                }
            }

            await next(context).ConfigureAwait(false);
        });
        SecurityHeaders.Use(app, security.Mode == SecurityMode.Network);
        var scheme = security.Mode == SecurityMode.Network ? "https" : "http";
        var allowedHosts = security.Mode == SecurityMode.Network
            ? WebRequestGuard.AllowedHosts(host)
            : null;
        app.Use(async (context, next) =>
        {
            var localPort = context.Connection.LocalPort;
            if (!WebRequestGuard.IsAllowedHost(
                    context.Request.Host.Value,
                    localPort,
                    allowedHosts))
            {
                await RejectAsync(
                        context,
                        "The request Host is not this workflow server.")
                    .ConfigureAwait(false);
                return;
            }

            if (WebRequestGuard.IsUnsafeMethod(context.Request.Method)
                && !WebRequestGuard.IsSameOrigin(
                    context.Request.Headers.Origin,
                    localPort,
                    scheme,
                    allowedHosts))
            {
                await RejectAsync(
                        context,
                        "Cross-origin changes are not allowed.")
                    .ConfigureAwait(false);
                return;
            }

            await next(context).ConfigureAwait(false);
        });
        AuthEndpoints.UseNetworkGate(app, security, rateLimiter);
        SystemEndpoints.UseIdempotency(app, new IdempotencyStore());

        var uiRoot = UiHosting.Resolve(options.UiDirectory);
        UiHosting.Map(app, uiRoot);

        var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
        var store = new WorkflowRunStore(Path.Combine(options.DataDirectory, "runs.db"));
        HostPermissions.RestrictFile(store.DatabasePath);
        var reportingStore = new ReportingStore(Path.Combine(options.DataDirectory, "reporting.db"));
        HostPermissions.RestrictFile(reportingStore.DatabasePath);
        var reportingPublications = new ReportPublicationService(reportingStore);
        var operationsStore = new OperationsStore(
            Path.Combine(options.DataDirectory, "operations.db"));
        var runObserver = new OperationsRunObserver(operationsStore, options.DataDirectory);
        store.AddLifecycleObserver(runObserver);
        runObserver.ReplaySpool();
        runObserver.ReconcileLinkedRuns(store);
        DiagnosticApiMiddleware.UseHostDiagnostics(app, store);
        var diagnosticsHealth = new DiagnosticsHealth(options.DataDirectory);
        DiagnosticsHealth.RunCleanup(store, diagnosticsHealth);
        _ = Task.Run(
            () => RunDiagnosticsRetentionLoopAsync(
                store,
                diagnosticsHealth,
                operationsStore,
                app.Lifetime.ApplicationStopping));
        var projects = new ProjectStore(store.DatabasePath);
        var calendarStore = new CalendarStore(
            Path.Combine(options.DataDirectory, CalendarDatabaseFileName),
            new HostCalendarDirectory(securityStore, projects));
        HostPermissions.RestrictFile(calendarStore.DatabasePath);
        var batchStore = new BatchStore(store.DatabasePath);
        ExportService? exportService = null;
        var rbac = new RbacService(
            security.Store,
            projects,
            store,
            exportId => exportService?.ResolveProjectId(exportId),
            batchId => batchStore.Get(batchId)?.ProjectId);
        RbacAccess.UseAuthorization(app, rbac, auditTrail);
        CalendarEndpoints.Map(app, calendarStore, rbac, auditTrail);
        var runtimeSettingsTransport = new ProviderSettingsTransport(
            options.InferenceBaseAddress,
            options.RuntimeAdminToken,
            options.ProviderTimeout,
            options.RuntimeHttpClient);
        var googleCalendar = options.GoogleCalendar.Vault is null
            ? options.GoogleCalendar with
            {
                Vault = new RuntimeCalendarSecretVault(runtimeSettingsTransport),
            }
            : options.GoogleCalendar;
        var calendarConnections = new CalendarConnectionRuntime(
            calendarStore,
            rbac,
            auditTrail,
            googleCalendar,
            options.RuntimeHttpClient);
        CalendarEventEndpoints.Map(
            app,
            calendarStore,
            rbac,
            auditTrail,
            calendarConnections);
        CalendarEntriesEndpoints.Map(app, calendarStore, operationsStore, rbac);
        CalendarFeedsEndpoints.Map(app, calendarStore, rbac, auditTrail);
        CalendarConnectionsEndpoints.Map(app, calendarConnections);
        var oauth = new OAuthService(security, rbac, options.DataDirectory);
        var mcpBridge = new McpBridgeRuntime();
        if (security.Mode == SecurityMode.Network)
        {
            OAuthEndpoints.Map(app, security, oauth);
            McpEndpoints.Map(
                app,
                oauth,
                mcpBridge,
                options.McpRequestTimeout,
                options.McpMaxRequestBodyBytes,
                options.McpRateLimitPerMinute);
        }

        var runtime = new WorkflowStepRuntimeClient(
            options.InferenceBaseAddress,
            options.BearerToken,
            options.InferenceTimeout,
            options.RuntimeHttpClient);
        var connectionService = new ConnectionService(
            new ConnectionStore(Path.Combine(options.DataDirectory, "app.db")),
            runtimeSettingsTransport,
            projects);
        var connectionAuthorizer = new WorkflowStepConnectionAuthorizer(
            connectionService,
            capabilityIssuer);
        var runs = new WorkflowRunService(
            store,
            loader,
            runtime,
            connectionAuthorizer: connectionAuthorizer,
            stepTimeout: options.InferenceTimeout > TimeSpan.Zero
                ? options.InferenceTimeout
                : null);
        app.Lifetime.ApplicationStopped.Register(runtime.Dispose);
        app.Lifetime.ApplicationStopped.Register(capabilityIssuer.Dispose);
        // A revision owns its deadline. Its client must not time out first, or a
        // slow runtime would be reported as a runtime failure instead of a
        // timeout.
        var revisionRuntime = new WorkflowStepRuntimeClient(
            options.InferenceBaseAddress,
            options.BearerToken,
            Timeout.InfiniteTimeSpan,
            options.RuntimeHttpClient);
        app.Lifetime.ApplicationStopped.Register(revisionRuntime.Dispose);

        var workflowApi = new WorkflowApiService(
            options.WorkflowsDirectory,
            options.DataDirectory,
            loader);
        WorkflowApiEndpoints.Map(
            app,
            workflowApi,
            rbac,
            auditTrail);
        ProjectEndpoints.Map(
            app,
            new ProjectApi(projects, store.ListPendingApprovals),
            auditTrail,
            rbac);
        var uploads = new ProjectUploadStore(store.DatabasePath);
        var uploadService = new UploadService(
            projects,
            store.DatabasePath,
            uploads,
            maxUploadBytes);
        UploadEndpoints.Map(app, uploadService, auditTrail);
        var reportingArtifacts = new ArtifactApi(store, projects, uploads);
        ReportingDataProviders CreateReportingProviders(RbacPrincipal principal) =>
            new(
                operationsStore,
                projects,
                store,
                reportingArtifacts,
                workflowApi,
                new ReportingRbacDataAuthorizer(rbac, principal));
        var reportingGenerations = new ReportingGenerationService(
            reportingStore,
            reportingPublications,
            rbac,
            store,
            reportingArtifacts,
            auditTrail,
            options.DataDirectory,
            CreateReportingProviders,
            logger: app.Services.GetService<ILoggerFactory>()
                ?.CreateLogger("StoryForge.Host.Reporting"));
        exportService = new ExportService(
            projects,
            new ArtifactApi(store, projects, uploads),
            new QaStore(store.DatabasePath),
            uploads,
            options.DataDirectory);
        ExportEndpoints.Map(app, exportService, auditTrail);
        var hostSettings = new HostSettingsService(
            options.DataDirectory,
            security.Mode,
            host,
            port,
            security,
            maxJsonBodyBytes,
            maxUploadBytes);
        SettingsEndpoints.Map(app, hostSettings, auditTrail);
        AuditEndpoints.Map(app, auditTrail);
        var fullInstanceBackups = new FullInstanceBackupService(
            options.DataDirectory,
            options.BackupPolicy,
            app.Services.GetService<ILoggerFactory>()?.CreateLogger("StoryForge.Host.Backup"));
        HostBackupEndpoints.Map(
            app,
            new HostBackupService(options.DataDirectory),
            auditTrail);
        FullInstanceBackupEndpoints.Map(app, fullInstanceBackups);
        var diagnosticOccurrences = new DiagnosticsOccurrenceReader(
            store,
            options.InferenceBaseAddress,
            options.RuntimeAdminToken,
            options.RuntimeHttpClient);
        app.Lifetime.ApplicationStopped.Register(diagnosticOccurrences.Dispose);
        var diagnostics = new DiagnosticsBundleService(
            options.DataDirectory,
            security.Mode,
            host,
            port,
            options.InferenceBaseAddress,
            options.RuntimeAdminToken,
            diagnosticOccurrences);
        DiagnosticsEndpoints.Map(
            app,
            diagnostics,
            diagnosticOccurrences,
            auditTrail);
        TlsSettingsEndpoints.Map(
            app,
            new TlsSettingsService(
                options.DataDirectory,
                security.Mode,
                host,
                security.Certificate),
            auditTrail);
        var providers = new ProviderSettingsService(runtimeSettingsTransport);
        app.Lifetime.ApplicationStopped.Register(providers.Dispose);
        ProviderSettingsEndpoints.Map(app, providers, auditTrail);
        ConnectionEndpoints.Map(app, connectionService, auditTrail);
        ArtifactEndpoints.Map(
            app,
            new ArtifactApi(store, projects, uploads),
            new ArtifactReviewApi(store, projects),
            new ArtifactRevisionApi(
                store,
                projects,
                new ArtifactApi(store, projects),
                new RuntimeArtifactReviser(revisionRuntime),
                options.InferenceTimeout),
            auditTrail,
            rbac);
        OrganizationDocumentEndpoints.Map(
            app,
            new OrganizationDocumentApi(store),
            auditTrail);
        ReportingPublicationEndpoints.Map(app, reportingPublications, auditTrail, projects);
        ReportingCatalogEndpoints.Map(app, projects);
        ReportingGenerationEndpoints.Map(app, reportingGenerations, auditTrail);
        QaEndpoints.Map(
            app,
            new QaApi(
                new QaStore(store.DatabasePath),
                projects,
                new RuntimeQaJudge(runtime),
                options.InferenceTimeout),
            auditTrail);
        var runApi = new WorkflowRunApi(
            runs,
            loader,
            projects,
            uploadResolver: new WorkflowUploadInputResolver(uploadService, runtime),
            connections: connectionService,
            logger: app.Services.GetService<ILoggerFactory>()?
                .CreateLogger<WorkflowRunApi>());
        var hostRunStarter = new HostRunStarter(
            runApi,
            options.WorkflowsDirectory,
            options.DataDirectory,
            auditTrail,
            rbac);
        var runLinkReconciler = new OperationsRunLinkReconciler(store, runObserver);
        var outboxDispatcher = new OperationsOutboxDispatcher(
            operationsStore,
            hostRunStarter,
            runLinkReconciler,
            auditTrail);
        var ruleRunner = new OperationsRuleRunner(
            operationsStore,
            rbac,
            auditTrail,
            store);
        var timerLoop = new OperationsTimerLoop(
            ruleRunner,
            OperationsTimerLoop.ResolveInterval(
                Environment.GetEnvironmentVariable("STORYFORGE_OPERATIONS_TIMER_SECONDS")));
        var integrationService = new OperationsIntegrationService(
            operationsStore,
            new OperationsAuditRecorder(auditTrail),
            [
                new WebhookIntegrationAdapter(kind: IntegrationAdapterKinds.Webhook),
                new WebhookIntegrationAdapter(kind: IntegrationAdapterKinds.SignedWebhook),
            ],
            new RuntimeIntegrationSecretResolver(runtimeSettingsTransport));
        _ = OperationsEndpoints.Map(
            app,
            operationsStore,
            rbac,
            projects,
            store,
            auditTrail,
            hostRunStarter,
            outboxDispatcher,
            new WorkflowCatalog(options.WorkflowsDirectory, options.DataDirectory),
            integrationService);
        WorkflowRunEndpoints.Map(
            app,
            runApi,
            options.WorkflowsDirectory,
            auditTrail,
            rbac,
            options.DataDirectory,
            hostRunStarter);
        WorkflowBuilderEndpoints.Map(
            app,
            new WorkflowBuilderService(
                options.WorkflowsDirectory,
                options.DataDirectory,
                loader,
                runApi),
            projects,
            rbac,
            auditTrail);
        BatchEndpoints.Map(
            app,
            new BatchService(
                batchStore,
                runApi,
                loader,
                projects,
                options.WorkflowsDirectory,
                options.DataDirectory,
                logger: app.Services.GetService<ILoggerFactory>()?
                    .CreateLogger<BatchService>()),
            rbac,
            auditTrail);
        var system = new SystemService(
            options.DataDirectory,
            options.WorkflowsDirectory,
            options.InferenceBaseAddress,
            options.BearerToken,
            security.Mode,
            store: store,
            diagnosticsHealth: diagnosticsHealth);
        app.Lifetime.ApplicationStopped.Register(system.Dispose);
        SystemEndpoints.Map(app, system);
        AuthEndpoints.Map(app, security, rbac);
        RbacEndpoints.Map(app, security, rbac, auditTrail, operationsStore, calendarStore);
        UserPreferenceEndpoints.Map(app, security);
        _ = Task.Run(
            async () =>
            {
                try
                {
                    await runs.ResumeLoopAsync(
                            TimeSpan.FromMinutes(1),
                            app.Lifetime.ApplicationStopping)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Normal shutdown.
                }
                catch (Exception exception)
                {
                    RecordHostLoopFailure(store, exception);
                }
            },
            app.Lifetime.ApplicationStopping);
        _ = Task.Run(
            async () =>
            {
                try
                {
                    await outboxDispatcher.RunLoopAsync(
                            TimeSpan.FromSeconds(1),
                            app.Lifetime.ApplicationStopping)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Normal shutdown.
                }
                catch (Exception exception)
                {
                    RecordHostLoopFailure(store, exception);
                }
            },
            app.Lifetime.ApplicationStopping);
        _ = Task.Run(
            async () =>
            {
                try
                {
                    await integrationService.RunLoopAsync(
                            TimeSpan.FromSeconds(1),
                            app.Lifetime.ApplicationStopping)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Normal shutdown.
                }
                catch (Exception exception)
                {
                    RecordHostLoopFailure(store, exception);
                }
            },
            app.Lifetime.ApplicationStopping);
        AuditServerHandle? auditHandle = null;
        try
        {
            auditHandle = await AuditServer.StartAsync(
                    options.DataDirectory,
                    auditRemote,
                    cancellationToken)
                .ConfigureAwait(false);
            auditTrail.Attach(auditHandle.Service);
            await app.StartAsync(cancellationToken).ConfigureAwait(false);
            AuditEndpointSupport.RecordServiceLifecycle(
                auditTrail,
                started: true,
                mode: security.Mode.ToString());
            app.Lifetime.ApplicationStopped.Register(() =>
                AuditEndpointSupport.RecordServiceLifecycle(
                    auditTrail,
                    started: false,
                    mode: security.Mode.ToString()));
        }
        catch
        {
            if (auditHandle is not null)
            {
                await auditHandle.DisposeAsync().ConfigureAwait(false);
            }

            throw;
        }

        _ = Task.Run(
            async () =>
            {
                try
                {
                    await RunReportingGenerationLoopAsync(
                            reportingGenerations,
                            store,
                            app.Lifetime.ApplicationStopping)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Normal shutdown.
                }
                catch (Exception exception)
                {
                    RecordHostLoopFailure(store, exception);
                }
            },
            app.Lifetime.ApplicationStopping);
        _ = Task.Run(
            async () =>
            {
                try
                {
                    await ruleRunner.RunLoopAsync(
                            TimeSpan.FromMilliseconds(500),
                            app.Lifetime.ApplicationStopping)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Normal shutdown.
                }
                catch (Exception exception)
                {
                    RecordHostLoopFailure(store, exception);
                }
            },
            app.Lifetime.ApplicationStopping);
        _ = Task.Run(
            async () =>
            {
                try
                {
                    await timerLoop.RunLoopAsync(app.Lifetime.ApplicationStopping)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Normal shutdown.
                }
                catch (Exception exception)
                {
                    RecordHostLoopFailure(store, exception);
                }
            },
            app.Lifetime.ApplicationStopping);

        _ = Task.Run(
            async () =>
            {
                try
                {
                    await fullInstanceBackups
                        .RunScheduleLoopAsync(app.Lifetime.ApplicationStopping)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Normal shutdown.
                }
                catch (Exception exception)
                {
                    app.Services.GetService<ILoggerFactory>()?.CreateLogger(
                            "StoryForge.Host.Backup")
                        ?.LogWarning(
                            "Full-instance backup schedule loop stopped: {Type}",
                            exception.GetType().Name);
                }
            },
            app.Lifetime.ApplicationStopping);

        if (port == 0)
        {
            // Let Kestrel choose and bind the port in one step. Asking the OS
            // for a free port first leaves a window for another process to take
            // it before Kestrel binds.
            port = BoundPort(app);
        }

        hostSettings.SetBoundPort(port);
        diagnostics.SetBoundPort(port);
        var loggerFactory = app.Services.GetService<ILoggerFactory>();
        var bindsAllInterfaces = IsAllInterfacesHost(host);
        if (security.Mode == SecurityMode.Network && bindsAllInterfaces)
        {
            loggerFactory?.CreateLogger("StoryForge.Host.Network").LogWarning(
                "Network mode binds all interfaces ({Host}); clients on every "
                + "reachable network can access the login and API endpoints. "
                + "Restrict the bind address or use a firewall.",
                host);
        }

        if (security.Mode == SecurityMode.Network
            && mcpBridge.Bridge is null
            && !string.IsNullOrWhiteSpace(options.McpBridgeBaseAddress)
            && !string.IsNullOrWhiteSpace(options.McpBridgeSecret))
        {
            mcpBridge.SetBridge(new HttpMcpBridge(
                new Uri(options.McpBridgeBaseAddress),
                options.McpBridgeSecret));
        }

        var advertised = host;
        if (security.Mode == SecurityMode.Network
            && (advertised is "0.0.0.0" or "::" or "[::]"))
        {
            advertised = FirstLanAddress();
        }

        if (security.Mode == SecurityMode.Network
            && mcpBridge.Bridge is null
            && options.McpAutoStartBridge)
        {
            var bridgeHost = host is "0.0.0.0" or "::" or "[::]" ? "127.0.0.1" : host;
            var bridgeUrl = $"{scheme}://{FormatHost(bridgeHost)}:{port}";
            try
            {
                var started = await PythonMcpBridgeProcess.StartAsync(
                        options,
                        bridgeUrl,
                        options.DataDirectory,
                        loggerFactory?.CreateLogger("McpBridge"),
                        cancellationToken)
                    .ConfigureAwait(false);
                if (started is not null)
                {
                    mcpBridge.SetBridge(started);
                }
            }
            catch (OperationCanceledException)
            {
                await app.StopAsync().ConfigureAwait(false);
                if (auditHandle is not null)
                {
                    await auditHandle.DisposeAsync().ConfigureAwait(false);
                }

                mcpBridge.Dispose();
                throw;
            }
            catch (Exception exception)
            {
                loggerFactory?.CreateLogger("McpBridge").LogWarning(
                    "MCP bridge did not start: {Type}",
                    exception.GetType().Name);
            }
        }

        app.Lifetime.ApplicationStopped.Register(mcpBridge.Dispose);
        return new WebServerHandle(
            app,
            new Uri($"{scheme}://{FormatHost(advertised)}:{port}"),
            uiRoot,
            security.SetupToken,
            setupTokenFile,
            security.Fingerprint,
            security.Mode,
            auditHandle,
            mcpBridge,
            bindsAllInterfaces);
    }

    /// <summary>
    /// Reads the PFX password from a private file or the environment, so it is
    /// never an argument. A file on Unix must not be readable by other users.
    /// </summary>
    internal static string? ResolveCertificatePassword(WebCommandOptions options)
    {
        if (!string.IsNullOrEmpty(options.CertificatePassword))
        {
            return options.CertificatePassword;
        }

        var path = options.CertificatePasswordFile;
        if (!string.IsNullOrWhiteSpace(path))
        {
            if (!File.Exists(path))
            {
                throw new ArgumentException(
                    $"The certificate password file '{path}' was not found.");
            }

            if (!OperatingSystem.IsWindows())
            {
                const UnixFileMode shared =
                    UnixFileMode.GroupRead
                    | UnixFileMode.GroupWrite
                    | UnixFileMode.GroupExecute
                    | UnixFileMode.OtherRead
                    | UnixFileMode.OtherWrite
                    | UnixFileMode.OtherExecute;
                if ((File.GetUnixFileMode(path) & shared) != 0)
                {
                    throw new ArgumentException(
                        "The certificate password file must be owner-only (0600).");
                }
            }

            // Only the file's newline is noise; a password may contain spaces.
            var password = File.ReadAllText(path).TrimEnd('\r', '\n');
            if (password.Length == 0)
            {
                throw new ArgumentException("The certificate password file is empty.");
            }

            return password;
        }

        var environment = Environment.GetEnvironmentVariable("STORYFORGE_CERT_PASSWORD");
        return string.IsNullOrWhiteSpace(environment) ? null : environment;
    }

    /// <summary>The startup line for the setup token, never the token in a log.</summary>
    internal static string SetupMessage(string? token, string? file) =>
        file is null
            ? $"setup token: {token} (expires in 15 minutes; loopback only)"
            : $"setup token written to {file} "
                + "(owner-only; expires in 15 minutes; removed after setup)";

    private static async Task RejectAsync(HttpContext context, string error)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response
            .WriteAsJsonAsync(new { error })
            .ConfigureAwait(false);
    }

    private static async Task<byte[]?> ReadJsonBodyAsync(HttpRequest request, int limit)
    {
        using var buffered = new MemoryStream();
        var buffer = new byte[16 * 1024];
        while (true)
        {
            var read = await request.Body
                .ReadAsync(buffer.AsMemory(), request.HttpContext.RequestAborted)
                .ConfigureAwait(false);
            if (read == 0)
            {
                return buffered.ToArray();
            }

            if (buffered.Length + read > limit)
            {
                await DrainAsync(request.Body, request.HttpContext.RequestAborted)
                    .ConfigureAwait(false);
                return null;
            }

            buffered.Write(buffer, 0, read);
        }
    }

    private static async Task DrainAsync(Stream body, CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        try
        {
            while (await body
                .ReadAsync(buffer.AsMemory(), cancellationToken)
                .ConfigureAwait(false) > 0)
            {
            }
        }
        catch (BadHttpRequestException)
        {
            // The host body limit ends the drain; the caller still answers 413.
        }
        catch (IOException)
        {
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static async Task RejectJsonBodyAsync(HttpContext context, int maxJsonBodyBytes)
    {
        context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
        await context.Response
            .WriteAsJsonAsync(new
            {
                error = $"A JSON body can have at most {maxJsonBodyBytes} bytes.",
            })
            .ConfigureAwait(false);
    }

    internal static bool IsAllInterfacesHost(string? host) =>
        host is "0.0.0.0" or "::" or "[::]";

    internal static string? AllInterfacesBindWarning(
        SecurityMode mode,
        bool bindsAllInterfaces) =>
        mode == SecurityMode.Network && bindsAllInterfaces
            ? "warning: Network mode binds all interfaces. Clients on every "
                + "network that can reach this machine can access the login and "
                + "API endpoints. Restrict --host or use a firewall."
            : null;

    internal static AuditRemoteListener? ResolveAuditRemoteListener(
        string? value,
        SecurityMode mode,
        IPAddress bindAddress,
        int hostPort,
        X509Certificate2? certificate)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (mode != SecurityMode.Network || certificate is null)
        {
            throw new InvalidOperationException(
                "An audit remote URL requires Network mode with a TLS certificate.");
        }

        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var configured)
            || configured.Scheme != Uri.UriSchemeHttps
            || string.IsNullOrWhiteSpace(configured.Host)
            || !string.IsNullOrEmpty(configured.UserInfo)
            || !string.IsNullOrEmpty(configured.Query)
            || !string.IsNullOrEmpty(configured.Fragment))
        {
            throw new ArgumentException(
                "The audit remote URL must be an absolute https URL without user info, query or fragment.");
        }

        var path = configured.AbsolutePath.TrimEnd('/');
        if (path is not "" and not "/v1")
        {
            throw new ArgumentException(
                "The audit remote URL path must be /v1/.");
        }

        var remotePort = configured.Port;
        if (remotePort == hostPort)
        {
            throw new ArgumentException(
                "The audit remote port must differ from the host web port.");
        }

        var normalized = new UriBuilder(configured)
        {
            Path = "/v1/",
            Query = string.Empty,
            Fragment = string.Empty,
        }.Uri;
        return new AuditRemoteListener(
            normalized,
            bindAddress,
            remotePort,
            certificate);
    }

    public static bool IsLoopback(string? host) => WebRequestGuard.IsLoopbackHost(host);

    private static IPAddress ParseAddress(string host)
    {
        var value = host.Trim().Trim('[', ']');
        if (value.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            return IPAddress.Loopback;
        }

        if (IPAddress.TryParse(value, out var address))
        {
            return address;
        }

        throw new ArgumentException(
            $"'{host}' is not an IP address. Use 127.0.0.1, ::1, 0.0.0.0 or a LAN address.");
    }

    private static int BoundPort(WebApplication app)
    {
        var addresses = app.Services
            .GetRequiredService<IServer>()
            .Features
            .Get<IServerAddressesFeature>()?
            .Addresses;
        var bound = addresses?
            .Select(value => Uri.TryCreate(value, UriKind.Absolute, out var uri) ? uri : null)
            .FirstOrDefault(uri => uri is not null);
        return bound?.Port
            ?? throw new InvalidOperationException(
                "The server did not report the port it bound.");
    }

    private static string FirstLanAddress()
    {
        var addresses = Dns.GetHostAddresses(Dns.GetHostName())
            .Where(address => address.AddressFamily == AddressFamily.InterNetwork)
            .Where(address => !IPAddress.IsLoopback(address))
            .ToList();
        var preferred = addresses.FirstOrDefault(IsPrivate)
            ?? addresses.FirstOrDefault(address => !IsLinkLocal(address));
        return preferred?.ToString() ?? "127.0.0.1";
    }

    private static bool IsPrivate(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return bytes[0] == 10
            || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
            || (bytes[0] == 192 && bytes[1] == 168);
    }

    private static bool IsLinkLocal(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return bytes[0] == 169 && bytes[1] == 254;
    }

    private static string FormatHost(string host) =>
        host.Contains(':', StringComparison.Ordinal) ? $"[{host.Trim('[', ']')}]" : host;

    private static async Task RunReportingGenerationLoopAsync(
        ReportingGenerationService service,
        WorkflowRunStore store,
        CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    service.RunWorkerOnce("host-reporting-worker", cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    RecordHostLoopFailure(store, exception);
                }

                if (!await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    private static async Task RunDiagnosticsRetentionLoopAsync(
        WorkflowRunStore store,
        DiagnosticsHealth health,
        OperationsStore operations,
        CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(24));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                DiagnosticsHealth.RunCleanup(store, health);
                try
                {
                    // Idempotency records are retention-bound operation data.
                    operations.PurgeAllIdempotencyBefore(DateTimeOffset.UtcNow.AddHours(-24));
                }
                catch (Exception)
                {
                    // A retention failure must not stop the host loop.
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    private static void RecordHostLoopFailure(
        WorkflowRunStore store,
        Exception exception)
    {
        var traceId = Guid.NewGuid().ToString("N");
        try
        {
            var diagnosticEvent = DiagnosticFactory.CreateEvent(
                DiagnosticSeverity.Error,
                DiagnosticCategory.Host,
                DiagnosticSourceBoundary.HostApi,
                "run.resume-loop",
                "The background run resume loop stopped unexpectedly.",
                code: "host.resume-loop-failed",
                errorFamily: exception.GetType().Name,
                traceId: traceId,
                details: new Dictionary<string, object?>
                {
                    ["error_family"] = exception.GetType().Name,
                },
                exceptionType: exception.GetType().Name,
                exceptionStack: exception.ToString());
            store.InsertDiagnosticOccurrence(
                diagnosticEvent.ToOccurrence(errorFamily: exception.GetType().Name));
        }
        catch (Exception)
        {
            // A diagnostic write failure must not stop shutdown.
        }
    }
}
