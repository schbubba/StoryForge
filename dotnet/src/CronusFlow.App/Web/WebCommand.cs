using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using CronusFlow.Core.Compatibility;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.App.Web.Artifacts;
using CronusFlow.App.Web.Batches;
using CronusFlow.App.Web.Calendar;
using CronusFlow.App.Web.Email;
using CronusFlow.App.Web.Connections;
using CronusFlow.App.Web.Databases;
using CronusFlow.App.Web.Diagnostics;
using CronusFlow.App.Web.Exports;
using CronusFlow.App.Web.HostedDataPlane;
using CronusFlow.App.Web.Logging;
using CronusFlow.App.Web.Mcp;
using CronusFlow.App.Web.Operations;
using CronusFlow.App.Web.Projects;
using CronusFlow.App.Web.Reporting;
using CronusFlow.App.Web.Settings;
using CronusFlow.App.Web.SystemApi;
using CronusFlow.App.Web.Uploads;
using CronusFlow.App.Web.Webhooks;
using CronusFlow.App.Web.Workflows;
using CronusFlow.App.Workflows;
using CronusFlow.App.Workforce;
using CronusFlow.Calendar;
using CronusFlow.Calendar.Data;
using CronusFlow.Conductor.Projects;
using CronusFlow.Conductor.Workflows;
using CronusFlow.Conductor.Workflows.Runs;
using CronusFlow.Core.Diagnostics;
using CronusFlow.Core.Workflows;
using CronusFlow.Data;
using CronusFlow.Databases;
using CronusFlow.Email.Data;
using CronusFlow.Databases.Data;
using CronusFlow.Operations;
using CronusFlow.Operations.Data;
using CronusFlow.Organization;
using CronusFlow.Organization.Data;
using CronusFlow.Workforce.Data;
using CronusFlow.Reporting;
using CronusFlow.Reporting.Data;
using CronusFlow.Webhooks;
using CronusFlow.Webhooks.Data;
using CronusFlow.Workforce;

namespace CronusFlow.App.Web;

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

    /// <summary>
    /// Email provider gates and the local host allowlist. Disabled by default;
    /// Gmail and Microsoft Graph need explicit enablement.
    /// </summary>
    public EmailOptions Email { get; init; } = new();

    /// <summary>Optional full-instance backup policy for this server.</summary>
    internal BackupPolicy BackupPolicy { get; init; } = new();

    /// <summary>Optional hosted identity routes, OIDC providers and hosted data path.</summary>
    public HostedIdentityOptions HostedIdentity { get; init; } = new();

    /// <summary>Optional hosted data-plane settings supplied by a host or test.</summary>
    internal HostedDataPlaneOptions? HostedDataPlane { get; init; }

    /// <summary>Host-operator database target and egress policy for this server.</summary>
    internal DatabaseHostPolicy? DatabasePolicy { get; init; }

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
    private sealed class SecurityStoreOrganizationRoles(SecurityStore store)
        : CronusFlow.Identity.IHostedOrganizationRoleResolver
    {
        public Task<IReadOnlyList<string>> GetRolesAsync(
            string userId,
            string accountId,
            string organizationId,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            store.EnsureHostedUser(userId, userId);
            IReadOnlyList<string> roles = store.GetActiveOrganizationRoles(
                organizationId,
                RbacPrincipal.UserType,
                userId);
            return Task.FromResult(roles);
        }
    }
    /// <summary>File name of the separate business operations store.</summary>
    internal const string OperationsDatabaseFileName = "operations.db";

    internal static string? ResolveOrganizationTimeZone(
        string dataDirectory,
        string organizationId)
    {
        var operationsPath = Path.Combine(
            dataDirectory,
            OperationsDatabaseFileName);
        if (!File.Exists(operationsPath))
        {
            return null;
        }

        try
        {
            return new OperationsStore(operationsPath, ensureInitialized: false)
                .GetOrganizationTimeZone(organizationId)
                .TimeZone;
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or InvalidOperationException
            or Microsoft.Data.Sqlite.SqliteException
            or CronusFlowSchemaException)
        {
            return null;
        }
    }

    /// <summary>File name of the separate platform calendar store.</summary>
    internal const string CalendarDatabaseFileName = "calendar.db";

    /// <summary>File name of the separate platform webhook store.</summary>
    internal const string WebhooksDatabaseFileName = "webhooks.db";

    /// <summary>File name of the separate read-only database metadata store.</summary>
    internal const string DatabasesDatabaseFileName = "databases.db";

    internal static async Task EnsureDatabasesInitializedAsync(
        string dataDirectory,
        CancellationToken cancellationToken)
    {
        var coordinator = new CronusFlowSchemaCoordinator(
            new CronusFlowDataOptions(CronusFlowDataProvider.Sqlite, dataDirectory));
        await coordinator.InitializeAsync(
                [DatabasesModuleDatabase.CreateDescriptor()],
                cancellationToken)
            .ConfigureAwait(false);
    }

    internal static async Task EnsureOperationsInitializedAsync(
        string dataDirectory,
        CancellationToken cancellationToken)
    {
        var coordinator = new CronusFlowSchemaCoordinator(
            new CronusFlowDataOptions(CronusFlowDataProvider.Sqlite, dataDirectory));
        await coordinator.InitializeAsync(
                [OperationsModuleDatabase.CreateDescriptor()],
                cancellationToken)
            .ConfigureAwait(false);
    }

    internal static async Task EnsureWebhooksInitializedAsync(
        string dataDirectory,
        CancellationToken cancellationToken)
    {
        var coordinator = new CronusFlowSchemaCoordinator(
            new CronusFlowDataOptions(CronusFlowDataProvider.Sqlite, dataDirectory));
        await coordinator.InitializeAsync(
                [CronusFlow.Webhooks.Data.WebhooksModuleDatabase.CreateDescriptor()],
                cancellationToken)
            .ConfigureAwait(false);
    }

    internal static async Task EnsureCalendarInitializedAsync(
        string dataDirectory,
        CancellationToken cancellationToken)
    {
        var coordinator = new CronusFlowSchemaCoordinator(
            new CronusFlowDataOptions(CronusFlowDataProvider.Sqlite, dataDirectory));
        await coordinator.InitializeAsync(
                [CalendarModuleDatabase.CreateDescriptor()],
                cancellationToken)
            .ConfigureAwait(false);
    }

    internal static async Task EnsureEmailInitializedAsync(
        string dataDirectory,
        CancellationToken cancellationToken)
    {
        var coordinator = new CronusFlowSchemaCoordinator(
            new CronusFlowDataOptions(CronusFlowDataProvider.Sqlite, dataDirectory));
        await coordinator.InitializeAsync(
                [EmailModuleDatabase.CreateDescriptor()],
                cancellationToken)
            .ConfigureAwait(false);
    }

    internal static async Task EnsureReportingInitializedAsync(
        string dataDirectory,
        CancellationToken cancellationToken)
    {
        var coordinator = new CronusFlowSchemaCoordinator(
            new CronusFlowDataOptions(CronusFlowDataProvider.Sqlite, dataDirectory));
        await coordinator.InitializeAsync(
                [ReportingModuleDatabase.CreateDescriptor()],
                cancellationToken)
            .ConfigureAwait(false);
    }

    internal static async Task EnsureOrganizationInitializedAsync(
        string dataDirectory,
        CancellationToken cancellationToken)
    {
        var coordinator = new CronusFlowSchemaCoordinator(
            new CronusFlowDataOptions(CronusFlowDataProvider.Sqlite, dataDirectory));
        await coordinator.InitializeAsync(
                [OrganizationModuleDatabase.CreateDescriptor()],
                cancellationToken)
            .ConfigureAwait(false);
    }

    internal static async Task EnsureWorkforceInitializedAsync(
        string dataDirectory,
        CancellationToken cancellationToken)
    {
        var coordinator = new CronusFlowSchemaCoordinator(
            new CronusFlowDataOptions(CronusFlowDataProvider.Sqlite, dataDirectory));
        await coordinator.InitializeAsync(
                [WorkforceModuleDatabase.CreateDescriptor()],
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>File name of the separate email connection foundation store.</summary>
    internal const string EmailDatabaseFileName = "email.db";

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

        WebServerHandle? startedServer = null;
        try
        {
            startedServer = await StartAsync(options, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal shutdown when cancellation arrives before startup completes.
            return 0;
        }

        await using var server = startedServer!;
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

        // Remove database and email vault entries before any owner or
        // organization row is purged. A vault failure refuses the reset and
        // leaves rows and secrets intact (vault-before-rows ordering).
        var databasesResetPath = Path.Combine(
            options.DataDirectory, DatabasesDatabaseFileName);
        CronusFlow.Databases.IDatabasesStore? databasesForReset = null;
        DatabaseConnectionRecord[] resetDatabaseConnections = [];
        if (File.Exists(databasesResetPath))
        {
            await EnsureDatabasesInitializedAsync(options.DataDirectory, CancellationToken.None)
                .ConfigureAwait(false);
            databasesForReset = new DatabasesStore(databasesResetPath);
            resetDatabaseConnections = databasesForReset.ListAllConnections()
                .Where(connection => connection.SecretReference is not null
                    && connection.Status != DatabaseConnectionStatuses.Deleted)
                .ToArray();
        }

        string? emailResetPath = Path.Combine(options.DataDirectory, EmailDatabaseFileName);
        CronusFlow.Email.IEmailStore? emailForReset = null;
        CronusFlow.Email.EmailConnectionRecord[] resetEmailConnections = [];
        if (File.Exists(emailResetPath))
        {
            await EnsureEmailInitializedAsync(options.DataDirectory, CancellationToken.None)
                .ConfigureAwait(false);
            emailForReset = new CronusFlow.Email.EmailStore(
                emailResetPath,
                ensureInitialized: false);
            resetEmailConnections = emailForReset.ListAllConnections().ToArray();
        }

        if (resetDatabaseConnections.Length > 0 || resetEmailConnections.Length > 0)
        {
            using var resetTransport = new ProviderSettingsTransport(
                options.InferenceBaseAddress,
                options.RuntimeAdminToken,
                options.ProviderTimeout,
                options.RuntimeHttpClient);
            var databaseResetVault = new RuntimeDatabaseSecretVault(resetTransport);
            var emailResetVault = new RuntimeEmailSecretVault(resetTransport);
            try
            {
                foreach (var connection in resetDatabaseConnections)
                {
                    await databaseResetVault.GetStatusAsync(
                            connection.OrganizationId,
                            connection.ConnectionId,
                            CancellationToken.None)
                        .ConfigureAwait(false);
                }

                foreach (var connection in resetEmailConnections)
                {
                    await emailResetVault.GetStatusAsync(
                            connection.OrganizationId,
                            connection.ConnectionId,
                            CancellationToken.None)
                        .ConfigureAwait(false);
                }

                foreach (var connection in resetDatabaseConnections)
                {
                    await databaseResetVault.RemoveAsync(
                            connection.OrganizationId,
                            connection.ConnectionId,
                            CancellationToken.None)
                        .ConfigureAwait(false);
                }

                foreach (var connection in resetEmailConnections)
                {
                    await emailResetVault.RemoveAsync(
                            connection.OrganizationId,
                            connection.ConnectionId,
                            CancellationToken.None)
                        .ConfigureAwait(false);
                }
            }
            catch (DatabaseVaultException)
            {
                throw new InvalidOperationException(
                    "The database credential vault is not available; reset was refused.");
            }
            catch (EmailVaultException)
            {
                throw new InvalidOperationException(
                    "The email credential vault is not available; reset was refused and local data was kept.");
            }
            catch (ProviderSettingsException)
            {
                throw new InvalidOperationException(
                    "The email credential vault is not available; reset was refused and local data was kept.");
            }
        }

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
            await EnsureOperationsInitializedAsync(options.DataDirectory, CancellationToken.None)
                .ConfigureAwait(false);
            var operations = new OperationsStore(operationsPath, ensureInitialized: false);
            operations.PurgeAllData();
            HostPermissions.RestrictFile(operations.DatabasePath);
        }

        var calendarPath = Path.Combine(options.DataDirectory, CalendarDatabaseFileName);
        if (File.Exists(calendarPath))
        {
            await EnsureCalendarInitializedAsync(options.DataDirectory, CancellationToken.None)
                .ConfigureAwait(false);
            ICalendarStore calendar = new CalendarStore(calendarPath, ensureInitialized: false);
            calendar.PurgeAllData();
            HostPermissions.RestrictFile(calendar.DatabasePath);
        }

        var webhooksPath = Path.Combine(options.DataDirectory, WebhooksDatabaseFileName);
        if (File.Exists(webhooksPath))
        {
            await EnsureWebhooksInitializedAsync(options.DataDirectory, CancellationToken.None)
                .ConfigureAwait(false);
            var webhooks = new WebhookStore(webhooksPath);
            webhooks.PurgeAllData();
            HostPermissions.RestrictFile(webhooks.DatabasePath);
        }

        if (databasesForReset is not null)
        {
            databasesForReset.PurgeAllData();
            HostPermissions.RestrictFile(databasesForReset.DatabasePath);
        }

        if (emailForReset is not null)
        {
            emailForReset.PurgeAllData();
            HostPermissions.RestrictFile(emailForReset.DatabasePath);
        }

        var reportingPath = Path.Combine(options.DataDirectory, "reporting.db");
        if (File.Exists(reportingPath))
        {
            await EnsureReportingInitializedAsync(options.DataDirectory, CancellationToken.None)
                .ConfigureAwait(false);
            IReportingStore reporting = new ReportingStore(
                reportingPath,
                limits: null,
                ensureInitialized: false);
            reporting.PurgeAllData();
            HostPermissions.RestrictFile(reporting.DatabasePath);
        }

        var organizationPath = Path.Combine(
            options.DataDirectory,
            OrganizationModuleDatabase.DatabaseFileName);
        if (File.Exists(organizationPath))
        {
            await EnsureOrganizationInitializedAsync(options.DataDirectory, CancellationToken.None)
                .ConfigureAwait(false);
            await OrganizationModuleDatabase.PurgeAllDataAsync(
                    organizationPath,
                    CancellationToken.None)
                .ConfigureAwait(false);
            HostPermissions.RestrictFile(organizationPath);
        }

        var workforcePath = Path.Combine(
            options.DataDirectory,
            WorkforceModuleDatabase.DatabaseFileName);
        if (File.Exists(workforcePath))
        {
            await EnsureWorkforceInitializedAsync(options.DataDirectory, CancellationToken.None)
                .ConfigureAwait(false);
            await WorkforceModuleDatabase.PurgeAllDataAsync(
                    workforcePath,
                    CancellationToken.None)
                .ConfigureAwait(false);
            HostPermissions.RestrictFile(workforcePath);
        }

        var runsPath = Path.Combine(options.DataDirectory, "runs.db");
        if (File.Exists(runsPath))
        {
            var projectStore = new ProjectStore(runsPath);
            projectStore.PurgeAllDatedRecords();
            HostPermissions.RestrictFile(projectStore.DatabasePath);
        }

        var setupTokenFile = security.PrepareSetupToken(
            options.DataDirectory,
            outputRedirected);

        await output
            .WriteLineAsync(
                "owner reset: owner, additional users, organizations, roles, "
                + "service identities, connections, credentials, operations data, "
                + "calendar data, webhook data, database metadata, email data, organization data, reporting data, project dated records removed; project records, runs, artifacts and local owner preferences kept. Start the host again to set up.")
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
        options.Email.Validate();
        options.HostedIdentity.Validate();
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
        HostedIdentityHost? hostedIdentity = null;
        if (options.HostedIdentity.Enabled)
        {
            if (security.Mode != SecurityMode.Network)
            {
                throw new ArgumentException(
                    "Hosted identity routes require Network mode.",
                    nameof(options));
            }

            hostedIdentity = await HostedIdentityHost.CreateAsync(
                    options,
                    new SecurityStoreOrganizationRoles(security.Store),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        var hostedDataPlaneOptions = options.HostedDataPlane
            ?? HostedDataPlaneOptions.FromEnvironment(options.DataDirectory);
        var hostedDataPlane = await HostedDataPlaneHost.CreateAsync(
                hostedDataPlaneOptions,
                cancellationToken)
            .ConfigureAwait(false);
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

        builder.Services.AddDatabasesData(
            Path.Combine(options.DataDirectory, DatabasesDatabaseFileName));
        builder.Services.AddWebhooksData(
            Path.Combine(options.DataDirectory, WebhooksDatabaseFileName));
        builder.Services.AddCalendarData(
            Path.Combine(options.DataDirectory, CalendarDatabaseFileName));
        builder.Services.AddEmailData(
            Path.Combine(options.DataDirectory, EmailDatabaseFileName));
        builder.Services.AddReportingData(
            Path.Combine(options.DataDirectory, ReportingModuleDatabase.DatabaseFileName));
        builder.Services.AddOrganizationData(
            Path.Combine(options.DataDirectory, OrganizationModuleDatabase.DatabaseFileName));
        builder.Services.AddWorkforceData(
            Path.Combine(options.DataDirectory, WorkforceModuleDatabase.DatabaseFileName),
            new WorkforceAuditSink(auditTrail));
        builder.Services.AddScoped<WorkforceTransactionRunner>();
        builder.Services.AddScoped<IWorkforceUnitDirectory, WorkforceUnitDirectory>();
        builder.Services.AddScoped<IOrganizationWorkforceDirectory, OrganizationWorkforceDirectory>();
        builder.Services.AddScoped<IOrganizationUnitArchivePreCheck, WorkforceOrganizationUnitArchivePreCheck>();
        builder.Services.AddScoped<IOrganizationTemplateWorkforceTarget, WorkforceTemplateTarget>();
        builder.Services.AddScoped<IOrganizationTemplateReferenceDirectory>(provider =>
            new OrganizationTemplateReferenceDirectory(
                provider.GetRequiredService<IOrganizationGovernanceService>(),
                provider.GetRequiredService<OrganizationDbContext>(),
                options.WorkflowsDirectory,
                options.DataDirectory));
        var app = builder.Build();
        WorkflowDraftMigration.MigrateLegacyDrafts(
            options.DataDirectory,
            app.Services.GetService<ILoggerFactory>()?.CreateLogger("WorkflowDraftMigration"));
        var rateLimiter = new HostApiRateLimiter(
            options.RateLimit,
            auditTrail,
            app.Services.GetService<ILoggerFactory>()?.CreateLogger("CronusFlow.Host.RateLimit"),
            hosted: hostedDataPlane.RequestRateLimiter);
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
        if (hostedIdentity is not null)
        {
            hostedIdentity.UseMiddleware(app);
            HostedTenantContextMiddleware.Use(
                app,
                hostedIdentity,
                hostedDataPlane,
                hostedDataPlane.TimeProvider);
        }

        AuthEndpoints.UseNetworkGate(app, security, rateLimiter);
        SystemEndpoints.UseIdempotency(
            app,
            new IdempotencyStore(),
            hostedDataPlane.RequestIdempotency);

        var uiRoot = UiHosting.Resolve(options.UiDirectory);
        UiHosting.Map(app, uiRoot);

        var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
        IArtifactContentBackend? hostedArtifactContent = hostedDataPlane.ObjectStorage is null
            ? null
            : new HostedArtifactContentBackend(
                hostedDataPlane.ObjectStorage,
                organizationId => hostedIdentity?.FindActiveAccountIdForOrganization(organizationId),
                organizationId => hostedIdentity?.ListAccountIdsForOrganization(organizationId) ?? []);
        var store = new WorkflowRunStore(
            Path.Combine(options.DataDirectory, "runs.db"),
            hostedArtifactContent);
        HostPermissions.RestrictFile(store.DatabasePath);
        await EnsureReportingInitializedAsync(options.DataDirectory, cancellationToken)
            .ConfigureAwait(false);
        await EnsureOrganizationInitializedAsync(options.DataDirectory, cancellationToken)
            .ConfigureAwait(false);
        await EnsureWorkforceInitializedAsync(options.DataDirectory, cancellationToken)
            .ConfigureAwait(false);
        HostPermissions.RestrictFile(Path.Combine(
            options.DataDirectory,
            WorkforceModuleDatabase.DatabaseFileName));
        var organizationDatabasePath = Path.Combine(
            options.DataDirectory,
            OrganizationModuleDatabase.DatabaseFileName);
        HostPermissions.RestrictFile(organizationDatabasePath);
        var organizationSyncLogger = app.Services
            .GetService<ILoggerFactory>()?
            .CreateLogger("CronusFlow.Host.OrganizationSync");
        var organizationSync = OrganizationSecurityBridge.ForStore(
            app.Services.GetRequiredService<IServiceScopeFactory>(),
            security.Store,
            organizationSyncLogger);
        await organizationSync.InitializeAsync(
                () => security.Store.ListOrganizations()
                    .Select(OrganizationSecurityBridge.ToProjection)
                    .ToArray(),
                cancellationToken)
            .ConfigureAwait(false);
        try
        {
            await organizationSync.PruneProcessedAsync(
                    DateTimeOffset.UtcNow - OrganizationSyncRetention.ProcessedRetention,
                    OrganizationSyncRetention.PruneBatchLimit,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            organizationSyncLogger?.LogWarning(
                exception,
                "Organization synchronization processed-row pruning failed at startup.");
        }

        var organizationReconciliation = new OrganizationReconciliation(
            app.Services.GetRequiredService<IServiceScopeFactory>());
        var startupOrganizationReport = await organizationReconciliation.VerifyAsync(
                security.Store.ListOrganizations()
                    .Select(OrganizationSecurityBridge.ToProjection)
                    .ToArray(),
                cancellationToken)
            .ConfigureAwait(false);
        if (!startupOrganizationReport.Valid)
        {
            organizationSyncLogger?.LogWarning(
                "Organization registry drift was reported at startup: {DriftCount} drift entries, {PendingSyncCount} pending sync items.",
                startupOrganizationReport.Drifts.Count,
                startupOrganizationReport.PendingSyncCount);
        }

        security.Store.OrganizationProjectionSink =
            (organizationId, record, eventType) =>
                organizationSync.NotifySecurityOrganizationChanged(
                    organizationId,
                    record,
                    eventType);
        StartLocalLoopUnlessHosted(
            hostedDataPlane,
            "organization_sync",
            token => RunOrganizationSyncLoopAsync(organizationSync, organizationSyncLogger, token),
            app.Lifetime.ApplicationStopping);
        IReportingStore reportingStore = new ReportingStore(
            Path.Combine(options.DataDirectory, ReportingModuleDatabase.DatabaseFileName),
            limits: null,
            ensureInitialized: false);
        HostPermissions.RestrictFile(reportingStore.DatabasePath);
        var reportingPublications = new ReportPublicationService(reportingStore);
        await EnsureOperationsInitializedAsync(options.DataDirectory, cancellationToken)
            .ConfigureAwait(false);
        IOperationsStore operationsStore = new OperationsStore(
            Path.Combine(options.DataDirectory, "operations.db"), ensureInitialized: false);
        var runObserver = new OperationsRunObserver(operationsStore, options.DataDirectory);
        store.AddLifecycleObserver(runObserver);
        runObserver.ReplaySpool();
        runObserver.ReconcileLinkedRuns(store);
        DiagnosticApiMiddleware.UseHostDiagnostics(app, store);
        var diagnosticsHealth = new DiagnosticsHealth(options.DataDirectory);
        DiagnosticsHealth.RunCleanup(store, diagnosticsHealth);
        var projects = new ProjectStore(store.DatabasePath);
        try
        {
            projects.PurgeExpiredIdempotency(DateTimeOffset.UtcNow);
        }
        catch (Exception)
        {
            // Startup idempotency cleanup is best effort; the periodic loop retries.
        }

        await EnsureCalendarInitializedAsync(options.DataDirectory, cancellationToken)
            .ConfigureAwait(false);
        ICalendarStore calendarStore = new CalendarStore(
            Path.Combine(options.DataDirectory, CalendarDatabaseFileName),
            new HostCalendarDirectory(securityStore, projects),
            ensureInitialized: false);
        HostPermissions.RestrictFile(calendarStore.DatabasePath);
        await EnsureWebhooksInitializedAsync(options.DataDirectory, cancellationToken)
            .ConfigureAwait(false);
        var webhooksStore = app.Services.GetRequiredService<IWebhooksStore>();
        HostPermissions.RestrictFile(webhooksStore.DatabasePath);
        await EnsureDatabasesInitializedAsync(options.DataDirectory, cancellationToken)
            .ConfigureAwait(false);
        var databasesStore = new DatabasesStore(
            Path.Combine(options.DataDirectory, DatabasesDatabaseFileName));
        HostPermissions.RestrictFile(databasesStore.DatabasePath);
        try
        {
            databasesStore.PurgeIdempotencyBefore(
                DateTimeOffset.UtcNow.AddHours(-DatabaseLimits.IdempotencyRetentionHours));
        }
        catch (Exception)
        {
            // Startup idempotency cleanup is best effort.
        }
        await EnsureEmailInitializedAsync(options.DataDirectory, cancellationToken)
            .ConfigureAwait(false);
        CronusFlow.Email.IEmailStore emailStore = new CronusFlow.Email.EmailStore(
            Path.Combine(options.DataDirectory, EmailDatabaseFileName),
            ensureInitialized: false);
        HostPermissions.RestrictFile(emailStore.DatabasePath);
        try
        {
            emailStore.PurgeAllIdempotencyBefore(
                DateTimeOffset.UtcNow.AddHours(-CronusFlow.Email.EmailLimits.IdempotencyRetentionHours));
        }
        catch (Exception)
        {
            // Startup retention cleanup is best effort; the periodic loop retries.
        }
        var webhookRetentionDays =
            CronusFlow.Webhooks.WebhookRetention.ResolveFromEnvironment();
        try
        {
            webhooksStore.PurgeExpired(DateTimeOffset.UtcNow, webhookRetentionDays);
        }
        catch (Exception)
        {
            // Startup retention cleanup is best effort; the periodic loop retries.
        }

        var webhookRunObserver = new WebhooksRunObserver(
            webhooksStore, auditTrail, options.DataDirectory, webhookRetentionDays);
        store.AddLifecycleObserver(webhookRunObserver);
        webhookRunObserver.ReplaySpool();
        StartLocalLoopUnlessHosted(
            hostedDataPlane,
            "diagnostics_retention",
            token => RunDiagnosticsRetentionLoopAsync(
                store,
                diagnosticsHealth,
                operationsStore,
                webhooksStore,
                emailStore,
                projects,
                webhookRetentionDays,
                token),
            app.Lifetime.ApplicationStopping);
        var batchStore = new BatchStore(store.DatabasePath);
        ExportService? exportService = null;
        var rbac = new RbacService(
            security.Store,
            projects,
            store,
            exportId => exportService?.ResolveProjectId(exportId),
            batchId => batchStore.Get(batchId)?.ProjectId);
        var reportTriggerService = new ReportTriggerService(
            reportingStore, reportingPublications, rbac);
        var reportingRuleAuthorityValidator = new ReportingRuleAuthorityValidator(
            reportingStore, reportingPublications, rbac);
        RbacAccess.UseAuthorization(app, rbac, auditTrail);
        CalendarEndpoints.Map(app, calendarStore, rbac, auditTrail);
        var runtimeSettingsTransport = new ProviderSettingsTransport(
            options.InferenceBaseAddress,
            options.RuntimeAdminToken,
            options.ProviderTimeout,
            options.RuntimeHttpClient);
        var hostedSecretVaults = HostedSecretVaults.TryCreate(hostedDataPlane.SecretManager);
        IWebhookSecretVault webhookSecretVault = hostedSecretVaults?.Webhook
            ?? new RuntimeWebhookSecretVault(runtimeSettingsTransport);
        IDatabaseSecretVault databaseSecretVault = hostedSecretVaults?.Database
            ?? new RuntimeDatabaseSecretVault(runtimeSettingsTransport);
        var databaseHostPolicy = options.DatabasePolicy
            ?? DatabaseHostPolicy.FromEnvironment(options.DataDirectory);
        var databaseQueryService = DatabasesEndpoints.CreateQueryService(
            databasesStore,
            rbac,
            auditTrail,
            databaseSecretVault,
            databaseHostPolicy);
        DatabasesEndpoints.Map(
            app,
            databasesStore,
            rbac,
            projects,
            auditTrail,
            databaseSecretVault,
            databaseHostPolicy,
            databaseQueryService);
        IEmailSecretVault emailSecretVault = hostedSecretVaults?.Email
            ?? new RuntimeEmailSecretVault(runtimeSettingsTransport);
        var emailOAuthStates = hostedDataPlane.CreateEmailOAuthStateStore();
        IHostedUploadContentBackend? hostedUploadContent = hostedDataPlane.ObjectStorage is null
            ? null
            : new HostedUploadContentBackend(hostedDataPlane.ObjectStorage);
        var uploads = new ProjectUploadStore(store.DatabasePath, hostedUploadContent);
        var emailProviders = new IEmailProvider[]
        {
            new LocalSmtpImapEmailProvider(
                trustedAuthServIds: options.Email.TrustedRelayAuthServIds),
            new GmailEmailProvider(options.Email),
            new MicrosoftGraphEmailProvider(options.Email),
        };
        var emailPrincipals = new RbacEmailPrincipalAuthority(rbac, projects);
        var emailAllowlist = new LocalEmailHostAllowlist(options.Email);
        var emailWorkflow = new EmailWorkflowService(
            emailStore,
            emailSecretVault,
            emailProviders,
            emailAllowlist,
            emailPrincipals,
            auditTrail,
            new EmailArtifactAttachmentContentSource(
                new ArtifactApi(store, projects, uploads),
                projects),
            new EmailHostLinkValidator(projects, store, operationsStore));
        var emailInboundTargets = new HostEmailInboundTargetValidator(
            projects,
            rbac,
            new WorkflowCatalog(options.WorkflowsDirectory, options.DataDirectory));
        var emailInbound = new EmailInboundService(
            emailStore,
            emailSecretVault,
            emailProviders,
            emailPrincipals,
            emailInboundTargets,
            auditTrail,
            allowlist: emailAllowlist);
        var webhooksRelay = new WebhooksOperationsEventRelay(
            operationsStore, webhooksStore, auditTrail, webhookRetentionDays);
        var webhooksDispatcher = new WebhooksOutboundDispatcher(
            webhooksStore, webhookSecretVault, auditTrail,
            retentionDays: webhookRetentionDays);
        app.Lifetime.ApplicationStopped.Register(webhooksDispatcher.Dispose);
        WebhooksEndpoints.Map(
            app,
            webhooksStore,
            rbac,
            projects,
            new WorkflowCatalog(options.WorkflowsDirectory, options.DataDirectory),
            auditTrail,
            webhookSecretVault,
            retentionDays: webhookRetentionDays);
        var googleCalendar = options.GoogleCalendar.Vault is null
            ? options.GoogleCalendar with
            {
                Vault = hostedSecretVaults?.Calendar
                    ?? new RuntimeCalendarSecretVault(runtimeSettingsTransport),
            }
            : options.GoogleCalendar;
        var calendarConnections = new CalendarConnectionRuntime(
            calendarStore,
            rbac,
            auditTrail,
            googleCalendar,
            options.RuntimeHttpClient,
            hostedDataPlane.CreateCalendarOAuthStateStore(googleCalendar.RedirectUri));
        var calendarSync = new CalendarSyncWorker(calendarConnections);
        CalendarEventEndpoints.Map(
            app,
            calendarStore,
            rbac,
            auditTrail,
            calendarConnections);
        CalendarFeedsEndpoints.Map(app, calendarStore, rbac, auditTrail);
        CalendarConnectionsEndpoints.Map(app, calendarConnections);
        EmailEndpoints.Map(
            app,
            emailStore,
            projects,
            rbac,
            auditTrail,
            emailSecretVault,
            options.Email,
            emailOAuthStates,
            emailWorkflow,
            emailProviders,
            emailInbound);
        StartLocalLoopUnlessHosted(
            hostedDataPlane,
            "email_outbox",
            token => RunEmailSendLoopAsync(emailWorkflow, token),
            app.Lifetime.ApplicationStopping);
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
        var reportTriggers = new ReportTriggerService(
            reportingStore,
            reportingPublications,
            rbac);
        var hostWorkflowSteps = new HostWorkflowStepRegistry(
        [
            new ReportingWorkflowStepHandler(reportTriggers, rbac, projects),
            new DatabaseWorkflowStepHandler(databaseQueryService, rbac),
        ]);
        var runs = new WorkflowRunService(
            store,
            loader,
            runtime,
            connectionAuthorizer: connectionAuthorizer,
            stepTimeout: options.InferenceTimeout > TimeSpan.Zero
                ? options.InferenceTimeout
                : null,
            approvalTimeZoneResolver: ResolveApprovalTimeZone,
            hostSteps: hostWorkflowSteps);

        string? ResolveApprovalTimeZone(string? organizationId, string? projectId)
        {
            var ownerOrganizationId = organizationId;
            if (string.IsNullOrWhiteSpace(ownerOrganizationId)
                && !string.IsNullOrWhiteSpace(projectId))
            {
                ownerOrganizationId = projects.Get(projectId)?.OrganizationId;
            }

            if (string.IsNullOrWhiteSpace(ownerOrganizationId))
            {
                return null;
            }

            try
            {
                return operationsStore.GetOrganizationTimeZone(ownerOrganizationId).TimeZone;
            }
            catch (Exception exception) when (
                exception is ArgumentException
                or InvalidOperationException
                or Microsoft.Data.Sqlite.SqliteException)
            {
                return null;
            }
        }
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
        var datedCalendarReader = new ProjectDatedRecordCalendarReader(
            projects,
            new WorkflowProjectDeliverableCatalogResolver(workflowApi));
        CalendarEntriesEndpoints.Map(
            app,
            calendarStore,
            operationsStore,
            rbac,
            datedCalendarReader,
            datedCalendarReader,
            store);
        ProjectEndpoints.Map(
            app,
            new ProjectApi(projects, store.ListPendingApprovals),
            auditTrail,
            rbac,
            new ProjectDatedRecordApi(
                projects,
                projects,
                organizationId => operationsStore
                    .GetOrganizationTimeZone(organizationId)
                    .TimeZone,
                workflowApi));
        var uploadService = new UploadService(
            projects,
            store.DatabasePath,
            uploads,
            maxUploadBytes,
            hostedContent: hostedUploadContent);
        UploadEndpoints.Map(app, uploadService, auditTrail);
        var reportingArtifacts = new ArtifactApi(store, projects, uploads);
        ReportingDataProviders CreateReportingProviders(RbacPrincipal principal) =>
            new(
                operationsStore,
                projects,
                store,
                reportingArtifacts,
                workflowApi,
                new ReportingRbacDataAuthorizer(rbac, principal),
                limits: null,
                databaseQueryService,
                databasesStore,
                rbac,
                principal);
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
                ?.CreateLogger("CronusFlow.Host.Reporting"));
        exportService = new ExportService(
            projects,
            new ArtifactApi(store, projects, uploads),
            new QaStore(store.DatabasePath),
            uploads,
            options.DataDirectory,
            hostedArtifactContent);
        ExportEndpoints.Map(app, exportService, auditTrail);
        HostedObjectExportEndpoints.Map(app, hostedDataPlane);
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
            app.Services.GetService<ILoggerFactory>()?.CreateLogger("CronusFlow.Host.Backup"));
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
        var providers = new ProviderSettingsService(
            runtimeSettingsTransport,
            hostedSecretVaults?.ProviderCredentials,
            hostedDataPlane.Enabled);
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
        ReportingPublicationEndpoints.Map(
            app,
            reportingPublications,
            auditTrail,
            projects,
            rbac,
            databasesStore);
        ReportingCatalogEndpoints.Map(app, projects, rbac, databasesStore);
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
        var emailTriggerWorker = new EmailInboundTriggerWorker(
            emailStore, hostRunStarter, emailInboundTargets, auditTrail);
        StartLocalLoopUnlessHosted(
            hostedDataPlane,
            "email_outbox",
            token => RunEmailInboundLoopAsync(emailInbound, emailTriggerWorker, token),
            app.Lifetime.ApplicationStopping);
        var webhooksTriggerWorker = new WebhooksInboundTriggerWorker(
            webhooksStore,
            hostRunStarter,
            projects,
            rbac,
            new WorkflowCatalog(options.WorkflowsDirectory, options.DataDirectory),
            auditTrail,
            retentionDays: webhookRetentionDays);
        var runLinkReconciler = new OperationsRunLinkReconciler(store, runObserver);
        var outboxDispatcher = new OperationsOutboxDispatcher(
            operationsStore,
            hostRunStarter,
            runLinkReconciler,
            auditTrail,
            reportTriggerService: reportTriggerService);
        var ruleRunner = new OperationsRuleRunner(
            operationsStore,
            rbac,
            auditTrail,
            store,
            reportingAuthorityValidator: reportingRuleAuthorityValidator);
        var timerLoop = new OperationsTimerLoop(
            ruleRunner,
            OperationsTimerLoop.ResolveInterval(
                BrandEnvironment.Get("CRONUSFLOW_OPERATIONS_TIMER_SECONDS")));
        var integrationService = new OperationsIntegrationService(
            operationsStore,
            new OperationsAuditRecorder(auditTrail),
            [
                new WebhookIntegrationAdapter(kind: IntegrationAdapterKinds.Webhook),
                new WebhookIntegrationAdapter(kind: IntegrationAdapterKinds.SignedWebhook),
            ],
            hostedSecretVaults?.IntegrationResolver
                ?? new RuntimeIntegrationSecretResolver(runtimeSettingsTransport));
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
            integrationService,
            reportingRuleAuthorityValidator);
        hostedDataPlane.RegisterJobHandlers(HostedLoopHandlers.Create(
            new HostedLoopServices
            {
                Runs = runs,
                OperationsOutbox = outboxDispatcher,
                OperationsIntegration = integrationService,
                OperationsRules = ruleRunner,
                OperationsTimer = timerLoop,
                WebhooksRelay = webhooksRelay,
                WebhooksOutbound = webhooksDispatcher,
                WebhooksInbound = webhooksTriggerWorker,
                EmailInbound = emailInbound,
                EmailTriggers = emailTriggerWorker,
                EmailWorkflow = emailWorkflow,
                CalendarSync = calendarSync,
                OrganizationSync = organizationSync,
                ReportingGeneration = reportingGenerations,
                FullInstanceBackup = fullInstanceBackups,
                Store = store,
                DiagnosticsHealth = diagnosticsHealth,
                OperationsStore = operationsStore,
                WebhooksStore = webhooksStore,
                EmailStore = emailStore,
                Projects = projects,
                WebhookRetentionDays = webhookRetentionDays,
            },
            new HostedLoopHandlerOptions
            {
                SchedulerLocks = hostedDataPlane.SchedulerLocks,
                MergeEvents = hostedDataPlane.MergeEvents,
                RuntimeAdmission = hostedDataPlane.RuntimeAdmission,
            }));
        if (hostedDataPlane.WorkerLoops.Count > 0)
        {
            var loopProducer = new HostedLoopProducer(
                hostedDataPlane,
                () => security.Store.ListOrganizations()
                    .Where(organization => string.Equals(
                        organization.Status,
                        "active",
                        StringComparison.Ordinal))
                    .Select(organization => organization.OrganizationId)
                    .ToArray(),
                async cancellationToken =>
                {
                    if (hostedIdentity is null)
                    {
                        return Array.Empty<HostedLoopTenant>();
                    }

                    var mappings = await hostedIdentity
                        .ListActiveTenantMappingsAsync(cancellationToken)
                        .ConfigureAwait(false);
                    return mappings
                        .Select(mapping => new HostedLoopTenant(
                            mapping.OrganizationId,
                            mapping.AccountId))
                        .ToArray();
                },
                hostedDataPlane.TimeProvider);
            _ = Task.Run(() => loopProducer.RunAsync(
                TimeSpan.FromSeconds(15),
                app.Lifetime.ApplicationStopping));
            _ = Task.Run(() => hostedDataPlane.RunWorkersAsync(app.Lifetime.ApplicationStopping));
        }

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
        AuthEndpoints.Map(
            app,
            security,
            rbac,
            hostedIdentity is null ? null : hostedIdentity.HandleMeAsync);
        hostedIdentity?.Map(app);
        RbacEndpoints.Map(
            app, security, rbac, auditTrail, operationsStore, calendarStore, webhooksStore,
            webhookSecretVault, databasesStore, databaseSecretVault,
            emailStore, emailSecretVault, emailOAuthStates, projects, databaseQueryService,
            organizationSync,
            hostedArtifactContent is HostedArtifactContentBackend hostedContent
                ? hostedContent.PurgeOrganizationAsync
                : null);
        OrganizationStructureEndpoints.Map(app, rbac, auditTrail);
        WorkforceEndpoints.Map(app, rbac, auditTrail);
        GovernanceEndpoints.Map(app, rbac, auditTrail);
        TemplateEndpoints.Map(app, rbac, auditTrail);
        UserPreferenceEndpoints.Map(app, security);
        _ = Task.Run(
            async () =>
            {
                if (hostedDataPlane.IsHostedLoopEnabled("run_resume"))
                {
                    return;
                }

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
                if (hostedDataPlane.IsHostedLoopEnabled("operations_outbox"))
                {
                    return;
                }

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
                if (hostedDataPlane.IsHostedLoopEnabled("operations_outbox"))
                {
                    return;
                }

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
        _ = Task.Run(
            async () =>
            {
                if (hostedDataPlane.IsHostedLoopEnabled("webhooks_outbox"))
                {
                    return;
                }

                try
                {
                    await webhooksRelay.RunLoopAsync(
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
                if (hostedDataPlane.IsHostedLoopEnabled("webhooks_outbox"))
                {
                    return;
                }

                try
                {
                    await webhooksDispatcher.RunLoopAsync(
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
                if (hostedDataPlane.IsHostedLoopEnabled("webhooks_inbound"))
                {
                    return;
                }

                try
                {
                    await webhooksTriggerWorker.RunLoopAsync(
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
                if (hostedDataPlane.IsHostedLoopEnabled("reporting_outbox"))
                {
                    return;
                }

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
                if (hostedDataPlane.IsHostedLoopEnabled("operations_outbox"))
                {
                    return;
                }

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
                if (hostedDataPlane.IsHostedLoopEnabled("operations_outbox"))
                {
                    return;
                }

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
                if (hostedDataPlane.IsHostedLoopEnabled("backup_schedule"))
                {
                    return;
                }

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
                            "CronusFlow.Host.Backup")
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
            loggerFactory?.CreateLogger("CronusFlow.Host.Network").LogWarning(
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

        var environment = BrandEnvironment.Get("CRONUSFLOW_CERT_PASSWORD");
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

    private static void StartLocalLoopUnlessHosted(
        HostedDataPlaneHost host,
        string loopName,
        Func<CancellationToken, Task> loop,
        CancellationToken stopping)
    {
        if (host.IsHostedLoopEnabled(loopName))
        {
            return;
        }

        _ = Task.Run(
            async () =>
            {
                try
                {
                    await loop(stopping).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Normal shutdown.
                }
            },
            stopping);
    }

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
        IOperationsStore operations,
        CronusFlow.Webhooks.IWebhooksStore webhooks,
        CronusFlow.Email.IEmailStore email,
        ProjectStore projects,
        int webhookRetentionDays,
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
                    var cutoff = DateTimeOffset.UtcNow.AddHours(-24);
                    operations.PurgeAllIdempotencyBefore(cutoff);
                    webhooks.PurgeAllIdempotencyBefore(cutoff);
                    email.PurgeAllIdempotencyBefore(cutoff);
                    projects.PurgeExpiredIdempotency(DateTimeOffset.UtcNow);
                    webhooks.PurgeExpired(DateTimeOffset.UtcNow, webhookRetentionDays);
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

    private static async Task RunOrganizationSyncLoopAsync(
        OrganizationSecurityBridge organizationSync,
        ILogger? logger,
        CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        var nextPruneAt = DateTimeOffset.UtcNow + OrganizationSyncRetention.PruneInterval;
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    await organizationSync.ProcessPendingAsync(cancellationToken)
                        .ConfigureAwait(false);
                    var now = DateTimeOffset.UtcNow;
                    if (now >= nextPruneAt)
                    {
                        await organizationSync.PruneProcessedAsync(
                                now - OrganizationSyncRetention.ProcessedRetention,
                                OrganizationSyncRetention.PruneBatchLimit,
                                cancellationToken)
                            .ConfigureAwait(false);
                        nextPruneAt = now + OrganizationSyncRetention.PruneInterval;
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception exception)
                {
                    // A synchronization or retention failure must not stop the
                    // host loop; pending rows stay for the next attempt and
                    // reconciliation.
                    logger?.LogWarning(
                        exception,
                        "Organization synchronization loop iteration failed.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    private static async Task RunEmailInboundLoopAsync(
        EmailInboundService inbound,
        EmailInboundTriggerWorker triggers,
        CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    await inbound.PollDueBindingsAsync(cancellationToken).ConfigureAwait(false);
                    await triggers.DispatchOnceAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception)
                {
                    // An inbound poll or trigger failure must not stop the host loop.
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    private static async Task RunEmailSendLoopAsync(
        EmailWorkflowService workflow,
        CancellationToken cancellationToken)
    {
        try
        {
            // Startup cleanup and approval expiry use the existing host loop seam.
            workflow.RunCleanup();
        }
        catch (Exception)
        {
            // Startup cleanup is best effort; the periodic loop retries.
        }

        var lastCleanup = DateTimeOffset.UtcNow;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    await workflow.ProcessDueSendsAsync("host", cancellationToken)
                        .ConfigureAwait(false);
                    if (DateTimeOffset.UtcNow - lastCleanup >= TimeSpan.FromHours(24))
                    {
                        workflow.RunCleanup();
                        lastCleanup = DateTimeOffset.UtcNow;
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception)
                {
                    // Provider or retention failure must not stop the host loop.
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
