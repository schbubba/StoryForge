using System.Text.Json;
using CronusFlow.App.Security;
using CronusFlow.App.Web.Calendar;
using CronusFlow.App.Web.Diagnostics;
using CronusFlow.App.Web.Email;
using CronusFlow.App.Web.Operations;
using CronusFlow.App.Web.Reporting;
using CronusFlow.App.Web.Settings;
using CronusFlow.App.Web.Webhooks;
using CronusFlow.Conductor.Projects;
using CronusFlow.Conductor.Workflows.Runs;
using CronusFlow.Email;
using CronusFlow.HostedData;
using CronusFlow.HostedData.Queue;
using CronusFlow.HostedData.State;
using CronusFlow.Identity;
using CronusFlow.Operations;
using CronusFlow.Organization;
using CronusFlow.Webhooks;

namespace CronusFlow.App.Web.HostedDataPlane;

/// <summary>Optional shared-state collaborators for hosted loop handlers.</summary>
internal sealed record HostedLoopHandlerOptions
{
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    public HostedSchedulerLockStore? SchedulerLocks { get; init; }

    public HostedMergeEventStore? MergeEvents { get; init; }

    public HostedRuntimeAdmissionService? RuntimeAdmission { get; init; }

    public int AdmissionMaxConcurrent { get; init; } = 1;

    public TimeSpan LeaseDuration { get; init; } = TimeSpan.FromSeconds(60);
}

/// <summary>
/// Existing App services that hosted leased workers can drive with one
/// process-once step. Only supplied services are registered, so parent wiring
/// stays explicit and self-hosted timers remain untouched when workers are off.
/// </summary>
internal sealed record HostedLoopServices
{
    public WorkflowRunService? Runs { get; init; }

    public OperationsOutboxDispatcher? OperationsOutbox { get; init; }

    public OperationsIntegrationService? OperationsIntegration { get; init; }

    public OperationsRuleRunner? OperationsRules { get; init; }

    public OperationsTimerLoop? OperationsTimer { get; init; }

    public WebhooksOperationsEventRelay? WebhooksRelay { get; init; }

    public WebhooksOutboundDispatcher? WebhooksOutbound { get; init; }

    public WebhooksInboundTriggerWorker? WebhooksInbound { get; init; }

    public EmailInboundService? EmailInbound { get; init; }

    public EmailInboundTriggerWorker? EmailTriggers { get; init; }

    public EmailWorkflowService? EmailWorkflow { get; init; }

    public CalendarSyncWorker? CalendarSync { get; init; }

    public OrganizationSecurityBridge? OrganizationSync { get; init; }

    public ReportingGenerationService? ReportingGeneration { get; init; }

    public FullInstanceBackupService? FullInstanceBackup { get; init; }

    public WorkflowRunStore? Store { get; init; }

    public DiagnosticsHealth? DiagnosticsHealth { get; init; }

    public IOperationsStore? OperationsStore { get; init; }

    public IWebhooksStore? WebhooksStore { get; init; }

    public IEmailStore? EmailStore { get; init; }

    public ProjectStore? Projects { get; init; }

    public int WebhookRetentionDays { get; init; } = WebhookRetention.DefaultDays;
}

/// <summary>Builds concrete leased-worker handlers from existing host services.</summary>
internal static class HostedLoopHandlers
{
    public static IReadOnlyList<IHostedJobHandler> Create(
        HostedLoopServices services,
        HostedLoopHandlerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        options ??= new HostedLoopHandlerOptions();
        var handlers = new List<IHostedJobHandler>();
        if (services.Runs is not null)
        {
            handlers.Add(new HostedRunResumeHandler(services.Runs, options));
        }

        if (services.OperationsOutbox is not null)
        {
            handlers.Add(new HostedOperationsOutboxHandler(services.OperationsOutbox, options));
        }

        if (services.OperationsIntegration is not null)
        {
            handlers.Add(new HostedOperationsIntegrationHandler(services.OperationsIntegration, options));
        }

        if (services.OperationsRules is not null)
        {
            handlers.Add(new HostedOperationsRulesHandler(services.OperationsRules, options));
        }

        if (services.OperationsTimer is not null)
        {
            handlers.Add(new HostedOperationsTimerHandler(services.OperationsTimer, options));
        }

        if (services.WebhooksRelay is not null)
        {
            handlers.Add(new HostedWebhooksRelayHandler(services.WebhooksRelay, options));
        }

        if (services.WebhooksOutbound is not null)
        {
            handlers.Add(new HostedWebhooksOutboxHandler(services.WebhooksOutbound, options));
        }

        if (services.WebhooksInbound is not null)
        {
            handlers.Add(new HostedWebhooksInboundHandler(services.WebhooksInbound, options));
        }

        if (services.EmailWorkflow is not null)
        {
            handlers.Add(new HostedEmailOutboxHandler(services.EmailWorkflow, options));
        }

        if (services.EmailInbound is not null || services.EmailTriggers is not null)
        {
            handlers.Add(new HostedEmailInboundHandler(
                services.EmailInbound,
                services.EmailTriggers,
                options));
        }

        if (services.CalendarSync is not null)
        {
            handlers.Add(new HostedCalendarSyncHandler(services.CalendarSync, options));
        }

        if (services.OrganizationSync is not null)
        {
            handlers.Add(new HostedOrganizationSyncHandler(services.OrganizationSync, options));
        }

        if (services.ReportingGeneration is not null)
        {
            handlers.Add(new HostedReportingOutboxHandler(services.ReportingGeneration, options));
        }

        if (services.FullInstanceBackup is not null)
        {
            handlers.Add(new HostedBackupScheduleHandler(services.FullInstanceBackup, options));
        }

        if (services.Store is not null
            && services.DiagnosticsHealth is not null
            && services.OperationsStore is not null
            && services.WebhooksStore is not null
            && services.EmailStore is not null
            && services.Projects is not null)
        {
            handlers.Add(new HostedDiagnosticsRetentionHandler(
                services.Store,
                services.DiagnosticsHealth,
                services.OperationsStore,
                services.WebhooksStore,
                services.EmailStore,
                services.Projects,
                services.WebhookRetentionDays,
                options));
        }

        return handlers;
    }
}

internal sealed record HostedLoopPayload(
    string? OrganizationId,
    string? AccountId,
    string? ConnectionId,
    string? EventKey)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static HostedLoopPayload Parse(string? payloadJson)
    {
        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            return new HostedLoopPayload(null, null, null, null);
        }

        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new HostedDataException(
                    "A hosted loop payload must be a JSON object.",
                    "loop_payload_invalid");
            }

            return new HostedLoopPayload(
                ReadOptionalString(document.RootElement, "organizationId"),
                ReadOptionalString(document.RootElement, "accountId"),
                ReadOptionalString(document.RootElement, "connectionId"),
                ReadOptionalString(document.RootElement, "eventKey"));
        }
        catch (JsonException)
        {
            throw new HostedDataException(
                "The hosted loop payload is not valid JSON.",
                "loop_payload_invalid");
        }
    }

    private static string? ReadOptionalString(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value)
            || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw new HostedDataException(
                $"The hosted loop payload field '{name}' must be a string.",
                "loop_payload_invalid");
        }

        var text = value.GetString();
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }
}

internal sealed record HostedLoopContext(
    HostedJobRecord Job,
    HostedJobScope Scope,
    HostedLoopPayload Payload,
    TimeProvider TimeProvider);

/// <summary>
/// Base handler with fail-closed scope enforcement. Trusted jobs are used only
/// by server-owned host sweeps; tenant jobs bind an explicit organization
/// context for the handler call and never accept ambient or client scope.
/// </summary>
internal abstract class HostedLoopHandlerBase : IHostedJobHandler
{
    private readonly bool _requireTenant;
    private readonly HostedLoopHandlerOptions _options;

    protected HostedLoopHandlerBase(
        string queue,
        string jobType,
        bool requireTenant,
        HostedLoopHandlerOptions options)
    {
        Queue = queue;
        JobType = jobType;
        _requireTenant = requireTenant;
        _options = options;
    }

    public string Queue { get; }

    public string JobType { get; }

    protected abstract Task ExecuteAsync(HostedLoopContext context, CancellationToken cancellationToken);

    public async Task HandleAsync(
        HostedJobRecord job,
        HostedJobScope scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(scope);
        if (!string.Equals(job.Queue, Queue, StringComparison.Ordinal)
            || !string.Equals(job.JobType, JobType, StringComparison.Ordinal))
        {
            throw new HostedDataException(
                "The claimed job does not match this handler registration.",
                "loop_job_mismatch");
        }

        if (!string.Equals(scope.JobId, job.JobId, StringComparison.Ordinal)
            || !string.Equals(scope.Queue, job.Queue, StringComparison.Ordinal)
            || scope.Trusted != job.Trusted
            || !string.Equals(scope.OrganizationId, job.OrganizationId, StringComparison.Ordinal))
        {
            throw new HostedDataException(
                "The claimed job scope does not match the job record.",
                "loop_scope_mismatch");
        }

        var payload = HostedLoopPayload.Parse(job.PayloadJson);
        if (payload.OrganizationId is not null
            && !string.Equals(payload.OrganizationId, scope.OrganizationId, StringComparison.Ordinal))
        {
            throw new HostedDataException(
                "The loop payload organization does not match the job scope.",
                "loop_scope_mismatch");
        }

        if (_requireTenant)
        {
            RequireTenant(scope);
        }
        else
        {
            RequireTrusted(scope);
        }

        var context = new HostedLoopContext(job, scope, payload, _options.TimeProvider);
        using var tenantScope = _requireTenant ? BeginTenantScope(job, scope, payload) : null;
        var sharedScope = _requireTenant
            ? HostedSharedScope.Tenant(scope.OrganizationId)
            : HostedSharedScope.ServerTrusted("background-worker");

        HostedMergeEventClaim? mergeClaim = null;
        if (_options.MergeEvents is not null && payload.EventKey is not null)
        {
            mergeClaim = await _options.MergeEvents.TryClaimAsync(
                    sharedScope,
                    EventType(),
                    payload.EventKey,
                    scope.JobId,
                    _options.TimeProvider.GetUtcNow(),
                    _options.LeaseDuration,
                    cancellationToken)
                .ConfigureAwait(false);
            if (mergeClaim.Outcome != HostedMergeEventOutcome.Claimed)
            {
                return;
            }
        }

        HostedLeaseRecord? schedulerLease = null;
        if (_options.SchedulerLocks is not null)
        {
            schedulerLease = await _options.SchedulerLocks.TryAcquireAsync(
                    sharedScope,
                    "hosted-loop",
                    SchedulerTarget(scope),
                    scope.JobId,
                    _options.TimeProvider.GetUtcNow(),
                    _options.LeaseDuration,
                    cancellationToken)
                .ConfigureAwait(false);
            if (schedulerLease is null)
            {
                if (mergeClaim is not null && _options.MergeEvents is not null && payload.EventKey is not null)
                {
                    await _options.MergeEvents.FailAsync(
                            sharedScope,
                            EventType(),
                            payload.EventKey,
                            scope.JobId,
                            _options.TimeProvider.GetUtcNow(),
                            "scheduler_busy",
                            retryable: true,
                            CancellationToken.None)
                        .ConfigureAwait(false);
                }

                throw new HostedDataException(
                    "Another host already holds the loop scheduler lock.",
                    "loop_scheduler_lock_busy");
            }
        }

        HostedAdmissionLease? admission = null;
        if (_requireTenant
            && _options.RuntimeAdmission is not null
            && _options.AdmissionMaxConcurrent > 0)
        {
            admission = await _options.RuntimeAdmission.TryAdmitAsync(
                    sharedScope,
                    "hosted-loop-" + Queue,
                    _options.AdmissionMaxConcurrent,
                    scope.JobId,
                    _options.TimeProvider.GetUtcNow(),
                    _options.LeaseDuration,
                    cancellationToken)
                .ConfigureAwait(false);
            if (admission is null)
            {
                await ReleaseSchedulerAsync(sharedScope, scope, mergeClaim, payload, "runtime_admission_cap_reached")
                    .ConfigureAwait(false);
                throw new HostedDataException(
                    "The hosted loop runtime admission cap is reached.",
                    "runtime_admission_cap_reached");
            }
        }

        try
        {
            await ExecuteAsync(context, cancellationToken).ConfigureAwait(false);
            if (mergeClaim is not null && _options.MergeEvents is not null && payload.EventKey is not null)
            {
                await _options.MergeEvents.CompleteAsync(
                        sharedScope,
                        EventType(),
                        payload.EventKey,
                        scope.JobId,
                        _options.TimeProvider.GetUtcNow(),
                        "completed",
                        cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch
        {
            if (mergeClaim is not null && _options.MergeEvents is not null && payload.EventKey is not null)
            {
                await _options.MergeEvents.FailAsync(
                        sharedScope,
                        EventType(),
                        payload.EventKey,
                        scope.JobId,
                        _options.TimeProvider.GetUtcNow(),
                        "handler_failed",
                        retryable: true,
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }

            throw;
        }
        finally
        {
            if (admission is not null && _options.RuntimeAdmission is not null)
            {
                await _options.RuntimeAdmission.ReleaseAsync(sharedScope, admission, CancellationToken.None)
                    .ConfigureAwait(false);
            }

            if (schedulerLease is not null && _options.SchedulerLocks is not null)
            {
                await _options.SchedulerLocks.ReleaseAsync(
                        sharedScope,
                        "hosted-loop",
                        SchedulerTarget(scope),
                        scope.JobId,
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }
        }
    }

    private static void RequireTenant(HostedJobScope scope)
    {
        if (scope.Trusted || string.IsNullOrWhiteSpace(scope.OrganizationId))
        {
            throw new HostedDataException(
                "This hosted loop requires an explicit tenant job scope.",
                "loop_tenant_scope_required");
        }
    }

    private static void RequireTrusted(HostedJobScope scope)
    {
        if (!scope.Trusted || scope.OrganizationId is not null)
        {
            throw new HostedDataException(
                "This hosted loop requires an explicit trusted server scope.",
                "loop_trusted_scope_required");
        }
    }

    private static IDisposable BeginTenantScope(
        HostedJobRecord job,
        HostedJobScope scope,
        HostedLoopPayload payload)
    {
        if (string.IsNullOrWhiteSpace(scope.OrganizationId))
        {
            throw new HostedDataException(
                "A tenant organization id is required.",
                "loop_tenant_scope_required");
        }

        var accountId = string.IsNullOrWhiteSpace(payload.AccountId)
            ? "hosted-worker"
            : payload.AccountId;
        return TenantContextScope.Begin(new TenantContext
        {
            OrganizationId = scope.OrganizationId,
            AccountId = accountId,
            PrincipalId = "hosted-worker",
            PrincipalType = "service",
            RequestId = job.JobId,
            JobId = job.JobId,
        });
    }

    private static string SchedulerTarget(HostedJobScope scope) =>
        $"{scope.Queue}.{scope.OrganizationId ?? "trusted"}";

    private string EventType()
    {
        var normalized = JobType.Trim().ToLowerInvariant();
        return normalized.Length <= 64 ? normalized : normalized[..64];
    }

    private async Task ReleaseSchedulerAsync(
        HostedSharedScope sharedScope,
        HostedJobScope scope,
        HostedMergeEventClaim? mergeClaim,
        HostedLoopPayload payload,
        string reason)
    {
        if (mergeClaim is not null && _options.MergeEvents is not null && payload.EventKey is not null)
        {
            await _options.MergeEvents.FailAsync(
                    sharedScope,
                    EventType(),
                    payload.EventKey,
                    scope.JobId,
                    _options.TimeProvider.GetUtcNow(),
                    reason,
                    retryable: true,
                    CancellationToken.None)
                .ConfigureAwait(false);
        }

        if (_options.SchedulerLocks is not null)
        {
            await _options.SchedulerLocks.ReleaseAsync(
                    sharedScope,
                    "hosted-loop",
                    SchedulerTarget(scope),
                    scope.JobId,
                    CancellationToken.None)
                .ConfigureAwait(false);
        }
    }
}

internal sealed class HostedRunResumeHandler : HostedLoopHandlerBase
{
    private readonly WorkflowRunService _runs;

    public HostedRunResumeHandler(WorkflowRunService runs, HostedLoopHandlerOptions options)
        : base("runs", "run.resume", requireTenant: false, options)
    {
        _runs = runs ?? throw new ArgumentNullException(nameof(runs));
    }

    protected override Task ExecuteAsync(HostedLoopContext context, CancellationToken cancellationToken) =>
        _runs.ResumeAsync(cancellationToken);
}

internal sealed class HostedOperationsOutboxHandler : HostedLoopHandlerBase
{
    private readonly OperationsOutboxDispatcher _dispatcher;

    public HostedOperationsOutboxHandler(
        OperationsOutboxDispatcher dispatcher,
        HostedLoopHandlerOptions options)
        : base("operations", "operations.outbox", requireTenant: false, options)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    protected override async Task ExecuteAsync(
        HostedLoopContext context,
        CancellationToken cancellationToken) =>
        _ = await _dispatcher.DispatchOnceAsync(cancellationToken).ConfigureAwait(false);
}

internal sealed class HostedOperationsIntegrationHandler : HostedLoopHandlerBase
{
    private readonly OperationsIntegrationService _service;

    public HostedOperationsIntegrationHandler(
        OperationsIntegrationService service,
        HostedLoopHandlerOptions options)
        : base("operations", "operations.integration", requireTenant: false, options)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
    }

    protected override async Task ExecuteAsync(
        HostedLoopContext context,
        CancellationToken cancellationToken) =>
        _ = await _service.DispatchOnceAsync(cancellationToken).ConfigureAwait(false);
}

internal sealed class HostedOperationsRulesHandler : HostedLoopHandlerBase
{
    private readonly OperationsRuleRunner _runner;

    public HostedOperationsRulesHandler(
        OperationsRuleRunner runner,
        HostedLoopHandlerOptions options)
        : base("operations", "operations.rules", requireTenant: false, options)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
    }

    protected override async Task ExecuteAsync(
        HostedLoopContext context,
        CancellationToken cancellationToken) =>
        _ = await _runner.ProcessOnceAsync(cancellationToken).ConfigureAwait(false);
}

internal sealed class HostedOperationsTimerHandler : HostedLoopHandlerBase
{
    private readonly OperationsTimerLoop _timer;

    public HostedOperationsTimerHandler(
        OperationsTimerLoop timer,
        HostedLoopHandlerOptions options)
        : base("operations", "operations.timer", requireTenant: false, options)
    {
        _timer = timer ?? throw new ArgumentNullException(nameof(timer));
    }

    protected override async Task ExecuteAsync(
        HostedLoopContext context,
        CancellationToken cancellationToken) =>
        _ = await _timer.TickAsync(cancellationToken).ConfigureAwait(false);
}

internal sealed class HostedWebhooksRelayHandler : HostedLoopHandlerBase
{
    private readonly WebhooksOperationsEventRelay _relay;

    public HostedWebhooksRelayHandler(
        WebhooksOperationsEventRelay relay,
        HostedLoopHandlerOptions options)
        : base("webhooks-outbox", "webhooks.event-relay", requireTenant: false, options)
    {
        _relay = relay ?? throw new ArgumentNullException(nameof(relay));
    }

    protected override Task ExecuteAsync(HostedLoopContext context, CancellationToken cancellationToken)
    {
        _ = _relay.RelayOnce(cancellationToken);
        return Task.CompletedTask;
    }
}

internal sealed class HostedWebhooksOutboxHandler : HostedLoopHandlerBase
{
    private readonly WebhooksOutboundDispatcher _dispatcher;

    public HostedWebhooksOutboxHandler(
        WebhooksOutboundDispatcher dispatcher,
        HostedLoopHandlerOptions options)
        : base("webhooks-outbox", "webhooks.outbox", requireTenant: false, options)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    protected override async Task ExecuteAsync(
        HostedLoopContext context,
        CancellationToken cancellationToken) =>
        _ = await _dispatcher.DispatchOnceAsync(cancellationToken).ConfigureAwait(false);
}

internal sealed class HostedWebhooksInboundHandler : HostedLoopHandlerBase
{
    private readonly WebhooksInboundTriggerWorker _worker;

    public HostedWebhooksInboundHandler(
        WebhooksInboundTriggerWorker worker,
        HostedLoopHandlerOptions options)
        : base("webhooks-inbound", "webhooks.inbound", requireTenant: false, options)
    {
        _worker = worker ?? throw new ArgumentNullException(nameof(worker));
    }

    protected override async Task ExecuteAsync(
        HostedLoopContext context,
        CancellationToken cancellationToken) =>
        _ = await _worker.DispatchOnceAsync(cancellationToken).ConfigureAwait(false);
}

internal sealed class HostedEmailOutboxHandler : HostedLoopHandlerBase
{
    private readonly EmailWorkflowService _workflow;

    public HostedEmailOutboxHandler(
        EmailWorkflowService workflow,
        HostedLoopHandlerOptions options)
        : base("email", "email.outbox", requireTenant: false, options)
    {
        _workflow = workflow ?? throw new ArgumentNullException(nameof(workflow));
    }

    protected override async Task ExecuteAsync(
        HostedLoopContext context,
        CancellationToken cancellationToken)
    {
        _ = await _workflow.ProcessDueSendsAsync("hosted-worker", cancellationToken)
            .ConfigureAwait(false);
        _ = _workflow.RunCleanup();
    }
}

internal sealed class HostedEmailInboundHandler : HostedLoopHandlerBase
{
    private readonly EmailInboundService? _inbound;
    private readonly EmailInboundTriggerWorker? _triggers;

    public HostedEmailInboundHandler(
        EmailInboundService? inbound,
        EmailInboundTriggerWorker? triggers,
        HostedLoopHandlerOptions options)
        : base("email", "email.inbound", requireTenant: false, options)
    {
        _inbound = inbound;
        _triggers = triggers;
        if (_inbound is null && _triggers is null)
        {
            throw new ArgumentException("At least one email inbound service is required.");
        }
    }

    protected override async Task ExecuteAsync(
        HostedLoopContext context,
        CancellationToken cancellationToken)
    {
        if (_inbound is not null)
        {
            _ = await _inbound.PollDueBindingsAsync(cancellationToken).ConfigureAwait(false);
        }

        if (_triggers is not null)
        {
            _ = await _triggers.DispatchOnceAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}

internal sealed class HostedReportingOutboxHandler : HostedLoopHandlerBase
{
    private readonly ReportingGenerationService _service;

    public HostedReportingOutboxHandler(
        ReportingGenerationService service,
        HostedLoopHandlerOptions options)
        : base("reporting", "reporting.outbox", requireTenant: false, options)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
    }

    protected override Task ExecuteAsync(HostedLoopContext context, CancellationToken cancellationToken)
    {
        _ = _service.RunWorkerOnce("hosted-reporting-worker", cancellationToken);
        return Task.CompletedTask;
    }
}

internal sealed class HostedCalendarSyncHandler : HostedLoopHandlerBase
{
    private readonly CalendarSyncWorker _worker;

    public HostedCalendarSyncHandler(
        CalendarSyncWorker worker,
        HostedLoopHandlerOptions options)
        : base("calendar", "calendar.sync", requireTenant: true, options)
    {
        _worker = worker ?? throw new ArgumentNullException(nameof(worker));
    }

    protected override async Task ExecuteAsync(
        HostedLoopContext context,
        CancellationToken cancellationToken)
    {
        _ = await _worker.RunOnceAsync(
                context.Scope.OrganizationId!,
                context.TimeProvider.GetUtcNow(),
                context.Payload.ConnectionId,
                cancellationToken)
            .ConfigureAwait(false);
    }
}

internal sealed class HostedOrganizationSyncHandler : HostedLoopHandlerBase
{
    private readonly OrganizationSecurityBridge _bridge;

    public HostedOrganizationSyncHandler(
        OrganizationSecurityBridge bridge,
        HostedLoopHandlerOptions options)
        : base("organization", "organization.sync", requireTenant: false, options)
    {
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
    }

    protected override async Task ExecuteAsync(
        HostedLoopContext context,
        CancellationToken cancellationToken)
    {
        _ = await _bridge.ProcessPendingAsync(cancellationToken).ConfigureAwait(false);
        _ = await _bridge.PruneProcessedAsync(
                context.TimeProvider.GetUtcNow() - OrganizationSyncRetention.ProcessedRetention,
                OrganizationSyncRetention.PruneBatchLimit,
                cancellationToken)
            .ConfigureAwait(false);
    }
}

internal sealed class HostedDiagnosticsRetentionHandler : HostedLoopHandlerBase
{
    private readonly WorkflowRunStore _store;
    private readonly DiagnosticsHealth _health;
    private readonly IOperationsStore _operations;
    private readonly IWebhooksStore _webhooks;
    private readonly IEmailStore _email;
    private readonly ProjectStore _projects;
    private readonly int _webhookRetentionDays;

    public HostedDiagnosticsRetentionHandler(
        WorkflowRunStore store,
        DiagnosticsHealth health,
        IOperationsStore operations,
        IWebhooksStore webhooks,
        IEmailStore email,
        ProjectStore projects,
        int webhookRetentionDays,
        HostedLoopHandlerOptions options)
        : base("diagnostics", "diagnostics.retention", requireTenant: false, options)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _health = health ?? throw new ArgumentNullException(nameof(health));
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _webhooks = webhooks ?? throw new ArgumentNullException(nameof(webhooks));
        _email = email ?? throw new ArgumentNullException(nameof(email));
        _projects = projects ?? throw new ArgumentNullException(nameof(projects));
        _webhookRetentionDays = webhookRetentionDays;
    }

    protected override Task ExecuteAsync(HostedLoopContext context, CancellationToken cancellationToken)
    {
        var now = context.TimeProvider.GetUtcNow();
        DiagnosticsHealth.RunCleanup(_store, _health, now);
        var idempotencyCutoff = now.AddHours(-24);
        _operations.PurgeAllIdempotencyBefore(idempotencyCutoff);
        _webhooks.PurgeAllIdempotencyBefore(idempotencyCutoff);
        _email.PurgeAllIdempotencyBefore(idempotencyCutoff);
        _projects.PurgeExpiredIdempotency(now);
        _webhooks.PurgeExpired(now, _webhookRetentionDays);
        return Task.CompletedTask;
    }
}

internal sealed class HostedBackupScheduleHandler : HostedLoopHandlerBase
{
    private readonly FullInstanceBackupService _backup;

    public HostedBackupScheduleHandler(
        FullInstanceBackupService backup,
        HostedLoopHandlerOptions options)
        : base("backup", "backup.schedule", requireTenant: false, options)
    {
        _backup = backup ?? throw new ArgumentNullException(nameof(backup));
    }

    protected override async Task ExecuteAsync(
        HostedLoopContext context,
        CancellationToken cancellationToken) =>
        _ = await _backup.RunDueAsync(context.TimeProvider.GetUtcNow(), cancellationToken)
            .ConfigureAwait(false);
}
