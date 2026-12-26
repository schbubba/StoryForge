using InferencePlatform.Client;
using InferencePlatform.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StoryForge.App.Web;
using StoryForge.App.Web.Calendar;
using StoryForge.App.Web.Connections;
using StoryForge.App.Web.Reporting;
using StoryForge.App.Web.Settings;
using StoryForge.App.Workflows;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Workflows;

namespace StoryForge.App;

/// <summary>
/// Console composition root for workflow packages, durable runs and the
/// workflow API.
/// </summary>
public static class Application
{
    private const string Usage =
        "StoryForge\n"
        + "\n"
        + "Usage:\n"
        + "  StoryForge.App workflow types\n"
        + "  StoryForge.App workflow list [--workflows <dir>]\n"
        + "  StoryForge.App workflow validate [--workflows <dir>]\n"
        + "  StoryForge.App workflow run --id <id> --version <v> --inputs <json>\n"
        + "      --project <projectId> [--workflows <dir>] [--provider <id>]\n"
        + "      [--model <id>] [--out <dir>] [--data <dir>]\n"
        + "  StoryForge.App workflow runs [--data <dir>] [--limit <n>]\n"
        + "  StoryForge.App workflow approve <runId> <stepId>\n"
        + "      --decision <approved|rejected|changes_requested>\n"
        + "      [--note <text>] [--actor <name>] [--data <dir>]\n"
        + "  StoryForge.App workflow cancel <runId> [--data <dir>]\n"
        + "  StoryForge.App workflow artifacts <runId> [--data <dir>]\n"
        + "  StoryForge.App workflow batch --inputs <json> --project <projectId>\n"
        + "      [--workflows <dir>] [--provider <id>] [--model <id>]\n"
        + "      [--out <dir>] [--data <dir>]\n"
        + "  StoryForge.App project backup <projectId> --to <archive> [--data <dir>]\n"
        + "  StoryForge.App project restore <archive> [--data <dir>] [--force]\n"
        + "  StoryForge.App diagnostics [--data <dir>] [--workflows <dir>] [--json]\n"
        + "  StoryForge.App diagnostics --errors [filters] [--json]\n"
        + "  StoryForge.App audit verify [--data <dir>] [--json]\n"
        + "  StoryForge.App audit backup --to <file> [--data <dir>] [--json]\n"
        + "  StoryForge.App audit restore <file> [--data <dir>] [--force] [--json]\n"
        + "  StoryForge.App audit purge --before <iso-time> [--data <dir>] [--json]\n"
        + "  StoryForge.App backup create --data <dir> [--output <dir>] [--passphrase-file <path>] [--json]\n"
        + "  StoryForge.App backup list --data <dir> [--json]\n"
        + "  StoryForge.App backup status --data <dir> [--json]\n"
        + "  StoryForge.App backup restore <archive> --data <dir> [--passphrase-file <path>] [--json]\n"
        + "  StoryForge.App reporting cleanup-snapshots --data <dir> [--json]\n"
        + "  StoryForge.App update check [--artifact <file>] [--json]\n"
        + "  StoryForge.App web [--workflows <dir>] [--data <dir>] [--ui <dir>]\n"
        + "      [--mode local|network] [--host <addr>] [--port <n>]\n"
        + "      [--cert <pfx>] [--cert-password-file <path>] [--create-cert]\n"
        + "      [--reset-owner] [--google-calendar] [--google-calendar-two-way]\n"
        + "      [--google-calendar-client-id <id>] [--google-calendar-redirect-uri <uri>]\n"
        + "\n"
        + "A run is stored under <data>/runs.db and can pause for approval.\n"
        + "\n"
        + "Configuration is read from appsettings.json and overridden by environment\n"
        + "variables, for example:\n"
        + "  STORYFORGE__INFERENCE__BASEADDRESS=http://127.0.0.1:8098\n"
        + "\n"
        + "Exit codes: 0 success, 2 usage, 3 unusable package, input or configuration,\n"
        + "4 inference or step failure, 130 cancelled.";

    /// <summary>Runs the command line and returns the process exit code.</summary>
    /// <remarks>
    /// Console logging goes to stderr so stdout carries command output only.
    /// No prompt or generated content is logged.
    /// </remarks>
    public static async Task<int> RunAsync(
        string[] args,
        TextWriter? standardOutput = null,
        TextWriter? standardError = null,
        bool? standardOutputIsTerminal = null)
    {
        var output = CreateOutputWriter(
            standardOutput ?? Console.Out,
            standardOutputIsTerminal
                ?? (standardOutput is null && !Console.IsOutputRedirected));
        // Diagnostics quote package and engine messages, so everything written
        // here is sanitized before it reaches the terminal.
        var error = new SanitizingTextWriter(standardError ?? Console.Error);

        if (args.Length > 0 && args[0] == "reporting")
        {
            return await ReportingCommand.RunAsync(args.Skip(1).ToArray(), output, error)
                .ConfigureAwait(false);
        }

        if (args.Length > 0 && args[0] == "reporting-pdf-worker")
        {
            return await PdfWorkerCommand.RunAsync(args.Skip(1).ToArray(), error)
                .ConfigureAwait(false);
        }

        if (args.Length > 0 && args[0] == "reporting-pdf-self-test")
        {
            return await PdfSelfTestCommand.RunAsync(args.Skip(1).ToArray(), output, error)
                .ConfigureAwait(false);
        }

        if (args.Length > 0 && args[0] == "workflow")
        {
            return await RunWorkflowAsync(args, output, error).ConfigureAwait(false);
        }

        if (args.Length > 0 && args[0] == "web")
        {
            return await RunWebAsync(args, output, error).ConfigureAwait(false);
        }

        if (args.Length > 0 && args[0] == "project")
        {
            return await RunProjectAsync(args, output, error).ConfigureAwait(false);
        }

        if (args.Length > 0 && args[0] == "diagnostics")
        {
            return await RunDiagnosticsAsync(args, output, error).ConfigureAwait(false);
        }

        if (args.Length > 0 && args[0] == "audit")
        {
            return await RunAuditAsync(args, output, error).ConfigureAwait(false);
        }

        if (args.Length > 0 && args[0] == "backup")
        {
            return await RunBackupAsync(args, output, error).ConfigureAwait(false);
        }

        if (args.Length > 0 && args[0] == "update")
        {
            return await UpdateCommand.RunAsync(args.Skip(1).ToArray(), output, error)
                .ConfigureAwait(false);
        }

        if (args.Length == 0 || args[0] is "--help" or "-h")
        {
            await output.WriteLineAsync(Usage).ConfigureAwait(false);
            return 0;
        }

        await error.WriteLineAsync($"Unknown command '{args[0]}'.").ConfigureAwait(false);
        await error.WriteLineAsync().ConfigureAwait(false);
        await error.WriteLineAsync(Usage).ConfigureAwait(false);
        return 2;
    }

    /// <summary>
    /// Wraps stdout only when it is a terminal. A pipe or file must keep the
    /// exact generated text, while a terminal must not receive escape sequences.
    /// </summary>
    internal static TextWriter CreateOutputWriter(TextWriter raw, bool isTerminal)
    {
        ArgumentNullException.ThrowIfNull(raw);
        return isTerminal ? new SanitizingTextWriter(raw) : raw;
    }

    internal static HostApplicationBuilderSettings HostSettings() => new()
    {
        // The working directory is not a trusted configuration source: a project
        // bundle can contain appsettings.json and redirect the inference endpoint.
        ContentRootPath = AppContext.BaseDirectory,
    };

    private static IHost CreateHost()
    {
        // Deliberately no args: the command line describes this tool, not
        // host configuration, and would otherwise be parsed as settings.
        var builder = Host.CreateApplicationBuilder(HostSettings());
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(options =>
            options.LogToStandardErrorThreshold = LogLevel.Trace);

        builder.Services.AddInferenceServiceClient(
            AppSetup.BindInferenceOptions(builder.Configuration));

        return builder.Build();
    }

    private static InferenceServiceOptions BindInference()
    {
        var builder = Host.CreateApplicationBuilder(HostSettings());
        builder.Logging.ClearProviders();
        return AppSetup.BindInferenceOptions(builder.Configuration);
    }

    private static HostRateLimitOptions BindRateLimits()
    {
        var builder = Host.CreateApplicationBuilder(HostSettings());
        builder.Logging.ClearProviders();
        return AppSetup.BindRateLimitOptions(builder.Configuration);
    }

    private static string? BindAuditRemoteUrl()
    {
        var builder = Host.CreateApplicationBuilder(HostSettings());
        builder.Logging.ClearProviders();
        return AppSetup.BindAuditRemoteUrl(builder.Configuration);
    }

    private static BackupPolicy BindBackupPolicy()
    {
        var builder = Host.CreateApplicationBuilder(HostSettings());
        builder.Logging.ClearProviders();
        return BackupPolicy.FromConfiguration(builder.Configuration);
    }

    private static CalendarGoogleOptions BindGoogleCalendar(
        CalendarGoogleOptions commandLine)
    {
        var builder = Host.CreateApplicationBuilder(HostSettings());
        builder.Logging.ClearProviders();
        return AppSetup.BindGoogleCalendarOptions(builder.Configuration, commandLine);
    }

    private static async Task<int> RunWorkflowAsync(
        string[] args,
        TextWriter output,
        TextWriter error)
    {
        var parsed = WorkflowCommandArguments.Parse(args);
        if (parsed.Action == WorkflowAction.Help)
        {
            if (parsed.Error is not null)
            {
                await error.WriteLineAsync(parsed.Error).ConfigureAwait(false);
                return 2;
            }

            await output.WriteLineAsync(
                    "Use 'workflow types', 'workflow list', 'workflow validate', "
                    + "'workflow run', 'workflow runs', 'workflow approve', "
                    + "'workflow cancel', 'workflow artifacts' or 'workflow batch'. "
                    + "'workflow --help' shows every option.")
                .ConfigureAwait(false);
            return 0;
        }

        try
        {
            if (parsed.Action is WorkflowAction.Run or WorkflowAction.Runs
                or WorkflowAction.Approve or WorkflowAction.Cancel
                or WorkflowAction.Artifacts or WorkflowAction.Batch)
            {
                using var cancellation = new CancellationTokenSource();
                ConsoleCancelEventHandler handler = (_, eventArgs) =>
                {
                    eventArgs.Cancel = true;
                    cancellation.Cancel();
                };
                Console.CancelKeyPress += handler;
                try
                {
                    var inference = BindInference();
                    using var runtime = new WorkflowStepRuntimeClient(
                        inference.BaseAddress,
                        inference.BearerToken,
                        inference.RequestTimeout);
                    var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
                    var database = Path.Combine(parsed.DataDirectory, "runs.db");
                    var store = new WorkflowRunStore(database);
                    var projects = new ProjectStore(database);
                    using var capabilityIssuer = CapabilityTokenIssuer.Ensure(
                        parsed.DataDirectory);
                    using var settingsTransport = new ProviderSettingsTransport(
                        inference.BaseAddress,
                        inference.AdminBearerToken ?? inference.BearerToken);
                    var connectionService = new ConnectionService(
                        new ConnectionStore(
                            Path.Combine(parsed.DataDirectory, "app.db")),
                        settingsTransport,
                        projects);
                    var authorizer = new WorkflowStepConnectionAuthorizer(
                        connectionService,
                        capabilityIssuer);
                    var service = new WorkflowRunService(
                        store,
                        loader,
                        runtime,
                        connectionAuthorizer: authorizer);
                    return await new WorkflowCommand(
                            service,
                            loader,
                            projects,
                            connectionService)
                        .ExecuteAsync(parsed, output, error, cancellation.Token)
                        .ConfigureAwait(false);
                }
                finally
                {
                    Console.CancelKeyPress -= handler;
                }
            }

            return await new WorkflowCommand()
                .ExecuteAsync(parsed, output, error)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is ArgumentException or IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync($"Cannot run 'workflow': {exception.Message}")
                .ConfigureAwait(false);
            return 3;
        }
    }

    private static async Task<int> RunProjectAsync(
        string[] args,
        TextWriter output,
        TextWriter error)
    {
        ProjectCommandOptions options;
        try
        {
            options = ProjectCommand.Parse(args.Skip(1).ToArray());
        }
        catch (ArgumentException exception)
        {
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return 2;
        }

        return await new ProjectCommand()
            .ExecuteAsync(options, output, error)
            .ConfigureAwait(false);
    }

    private static async Task<int> RunDiagnosticsAsync(
        string[] args,
        TextWriter output,
        TextWriter error)
    {
        DiagnosticsOptions options;
        try
        {
            options = DiagnosticsOptions.Parse(args.Skip(1).ToArray());
        }
        catch (ArgumentException exception)
        {
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return 2;
        }

        var inference = BindInference();
        return await DiagnosticsCommand.ExecuteAsync(
                options,
                inference.BaseAddress,
                inference.AdminBearerToken ?? inference.BearerToken,
                output,
                error)
            .ConfigureAwait(false);
    }

    private static async Task<int> RunAuditAsync(
        string[] args,
        TextWriter output,
        TextWriter error)
    {
        AuditCommandOptions options;
        try
        {
            options = AuditCommandOptions.Parse(args.Skip(1).ToArray());
        }
        catch (ArgumentException exception)
        {
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return 2;
        }

        try
        {
            return await AuditCommand.ExecuteAsync(options, output).ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is ArgumentException or IOException or UnauthorizedAccessException
            or InvalidDataException or InvalidOperationException
            or Microsoft.Data.Sqlite.SqliteException)
        {
            await error.WriteLineAsync($"Cannot run 'audit': {exception.Message}")
                .ConfigureAwait(false);
            return 3;
        }
    }

    private static async Task<int> RunBackupAsync(
        string[] args,
        TextWriter output,
        TextWriter error)
    {
        BackupCommandOptions options;
        try
        {
            options = BackupCommandOptions.Parse(args.Skip(1).ToArray());
        }
        catch (ArgumentException exception)
        {
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return 2;
        }

        try
        {
            return await BackupCommand.ExecuteAsync(options, output).ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is ArgumentException or IOException or UnauthorizedAccessException
            or InvalidDataException or InvalidOperationException
            or Microsoft.Data.Sqlite.SqliteException
            or System.Security.Cryptography.CryptographicException)
        {
            await error.WriteLineAsync($"Cannot run 'backup': {exception.Message}")
                .ConfigureAwait(false);
            return 3;
        }
    }

    private static async Task<int> RunWebAsync(
        string[] args,
        TextWriter output,
        TextWriter error)
    {
        WebCommandOptions options;
        try
        {
            options = WebCommandOptions.Parse(args.Skip(1).ToArray());
        }
        catch (ArgumentException exception)
        {
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return 2;
        }

        try
        {
            var inference = BindInference();
            options = options with
            {
                InferenceBaseAddress = inference.BaseAddress,
                BearerToken = inference.BearerToken,
                AdminBearerToken = inference.AdminBearerToken ?? inference.BearerToken,
                InferenceTimeout = inference.RequestTimeout,
                RateLimit = BindRateLimits(),
                AuditRemoteUrl = BindAuditRemoteUrl(),
                BackupPolicy = BindBackupPolicy(),
                GoogleCalendar = BindGoogleCalendar(options.GoogleCalendar),
            };

            using var cancellation = new CancellationTokenSource();
            ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                cancellation.Cancel();
            };

            Console.CancelKeyPress += onCancel;
            try
            {
                return await new WebCommand()
                    .RunAsync(options, output, cancellation.Token)
                    .ConfigureAwait(false);
            }
            finally
            {
                Console.CancelKeyPress -= onCancel;
            }
        }
        catch (OperationCanceledException)
        {
            await error.WriteLineAsync("Cancelled.").ConfigureAwait(false);
            return 130;
        }
        catch (Exception exception) when (
            exception is ArgumentException or IOException or UnauthorizedAccessException
            or InvalidOperationException)
        {
            await error.WriteLineAsync(
                    $"Cannot run '{args[0]}': {exception.Message}")
                .ConfigureAwait(false);
            return 3;
        }
    }
}
