using System.Text.Json;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Diagnostics;
using StoryForge.Operations;
using StoryForge.Operations.Audit;

namespace StoryForge.App.Web.Operations;

/// <summary>
/// Event-triggered rule evaluation loop. Claims pending rule runs with leases,
/// evaluates conditions against current state and executes the closed action
/// catalogue as the designated automation identity.
/// </summary>
internal sealed class OperationsRuleRunner
{
    private readonly OperationsStore _store;
    private readonly RbacService _rbac;
    private readonly OperationsAuditRecorder _audit;
    private readonly WorkflowRunStore? _diagnostics;
    private readonly TimeSpan _leaseDuration;
    private readonly string _leaseOwner =
        $"rules:{Environment.ProcessId}:{Guid.NewGuid():N}";
    private readonly SemaphoreSlim _signal = new(0, 1);

    public OperationsRuleRunner(
        OperationsStore store,
        RbacService rbac,
        AuditTrail? audit = null,
        WorkflowRunStore? diagnostics = null,
        TimeSpan? leaseDuration = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(rbac);
        _store = store;
        _rbac = rbac;
        _audit = new OperationsAuditRecorder(audit);
        _diagnostics = diagnostics;
        _leaseDuration = leaseDuration ?? TimeSpan.FromSeconds(30);
    }

    public void Notify()
    {
        try
        {
            if (_signal.CurrentCount == 0)
            {
                _signal.Release();
            }
        }
        catch (SemaphoreFullException)
        {
        }
    }

    public async Task RunLoopAsync(TimeSpan interval, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await ProcessOnceAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception)
            {
                // A transient storage failure must not stop evaluation; the
                // next tick re-reads the durable event cursor and pending runs.
            }

            try
            {
                await _signal.WaitAsync(interval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public Task<int> ProcessOnceAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = DateTimeOffset.UtcNow;
        _store.ExpireReservationHolds(now);
        _store.EnqueueEventRuleRuns(now);
        _store.RecoverExpiredRuleRuns(now);
        var claimed = _store.ClaimPendingRuleRuns(
            _leaseOwner, now + _leaseDuration, now, 20);
        var processed = 0;
        foreach (var run in claimed)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                ProcessRun(run, now);
                processed++;
            }
            catch (Exception)
            {
                FailRun(
                    run,
                    "run.error",
                    actionKind: null,
                    operationId: null,
                    outcomes: [],
                    now);
                processed++;
            }
        }

        return Task.FromResult(processed);
    }

    public Task<int> ProcessTimeTriggersOnceAsync(
        DateTimeOffset? nowOverride = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = (nowOverride ?? DateTimeOffset.UtcNow).ToUniversalTime();
        _store.ExpireReservationHolds(now);
        _store.EvaluateCommitmentRisk(now);
        var claimed = _store.ClaimDueTimeTriggers(
            _leaseOwner, now + _leaseDuration, now, 20);
        var processed = 0;
        foreach (var item in claimed)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_store.StartClaimedTimeTrigger(
                    item.Run.OrganizationId,
                    item.Trigger.TriggerId,
                    item.Run.LeaseToken!,
                    now))
            {
                continue;
            }

            try
            {
                ProcessTimeRun(item.Run, now);
                processed++;
            }
            catch (Exception)
            {
                FailRun(item.Run, "run.error", null, null, [], now);
                processed++;
            }
        }

        return Task.FromResult(processed);
    }

    private static bool IsTimeRun(RuleRunRecord run) =>
        run.EventId is null && run.TriggerId is not null;

    private void ProcessTimeRun(RuleRunRecord run, DateTimeOffset now)
    {
        var rule = _store.GetRule(run.OrganizationId, run.RuleId, run.RuleVersion);
        if (rule is null)
        {
            FailRun(run, "rule.missing", null, null, [], now);
            return;
        }

        var trigger = run.TriggerId is null
            ? null
            : _store.GetTrigger(run.OrganizationId, run.TriggerId);
        if (trigger is null
            || !string.Equals(trigger.Kind, RuleTriggerKinds.Time, StringComparison.Ordinal))
        {
            FailRun(run, "trigger.missing", null, null, [], now);
            return;
        }

        string? subjectType = null;
        string? subjectId = null;
        JsonElement? payload = null;
        if (RuleTimeSchedules.IsRelative(trigger.Definition))
        {
            var resolved = _store.ResolveRelativeReference(run.OrganizationId, rule);
            if (resolved is null || resolved.Instant is null)
            {
                SkipTimeReference(run, "reference.missing", now);
                return;
            }

            if (trigger.ScheduledReferenceAt is null
                || resolved.Instant.Value != trigger.ScheduledReferenceAt.Value)
            {
                SkipTimeReference(run, "reference.changed", now);
                return;
            }

            subjectType = resolved.SubjectType;
            subjectId = resolved.SubjectId;
            if (string.Equals(resolved.SubjectType, "commitment", StringComparison.Ordinal)
                && resolved.OperationId is not null)
            {
                payload = JsonSerializer.SerializeToElement(
                    new Dictionary<string, object?>
                    {
                        ["operationId"] = resolved.OperationId,
                    },
                    OperationsJson.Options);
            }
        }

        var sample = new RuleSampleEvent(
            "trigger.fired",
            BusinessEventSources.Internal,
            subjectType,
            subjectId,
            run.TriggerId,
            payload);
        EvaluateRuleRun(run, rule, sample, now);
    }

    private void SkipTimeReference(
        RuleRunRecord run,
        string failureCode,
        DateTimeOffset now)
    {
        var completed = _store.CompleteRuleRun(
            run.OrganizationId,
            run.RuleRunId,
            run.LeaseToken!,
            RuleRunStatuses.NotMatched,
            "reference_skipped",
            failureCode,
            null,
            [],
            now);
        if (completed is not null && run.TriggerId is not null)
        {
            _store.CompleteTimeTriggerReferenceSkipped(
                run.OrganizationId,
                run.TriggerId,
                run.LeaseToken!,
                failureCode,
                now);
        }
    }

    private void ProcessRun(RuleRunRecord run, DateTimeOffset now)
    {
        if (IsTimeRun(run))
        {
            ProcessTimeRun(run, now);
            return;
        }

        var rule = _store.GetRule(run.OrganizationId, run.RuleId, run.RuleVersion);
        if (rule is null)
        {
            FailRun(run, "rule.missing", null, null, [], now);
            return;
        }

        var businessEvent = run.EventId is null
            ? null
            : _store.GetBusinessEvent(run.OrganizationId, run.EventId);
        if (businessEvent is null)
        {
            FailRun(run, "event.missing", null, null, [], now);
            return;
        }

        JsonElement? payload = null;
        try
        {
            using var document = JsonDocument.Parse(businessEvent.PayloadJson);
            payload = document.RootElement.Clone();
        }
        catch (JsonException)
        {
        }

        var sample = new RuleSampleEvent(
            businessEvent.EventType,
            businessEvent.Source,
            businessEvent.SubjectType,
            businessEvent.SubjectId,
            businessEvent.CorrelationId,
            payload);
        EvaluateRuleRun(run, rule, sample, now);
    }

    private void EvaluateRuleRun(
        RuleRunRecord run,
        RuleRecord rule,
        RuleSampleEvent sample,
        DateTimeOffset now)
    {
        var designation = _store.GetAutomationIdentityDesignation(run.OrganizationId);
        if (designation is null
            || !string.Equals(
                designation.ServiceIdentityId,
                rule.AutomationIdentityId,
                StringComparison.Ordinal))
        {
            FailRun(run, "identity.not-designated", null, null, [], now);
            return;
        }

        var identityProblem = RuleAutomationPolicy.ValidateIdentityForDesignation(
            _rbac, run.OrganizationId, rule.AutomationIdentityId);
        if (identityProblem is not null)
        {
            FailRun(run, identityProblem, null, null, [], now);
            return;
        }

        var evaluation = _store.DryRunRule(
            run.OrganizationId, run.RuleId, run.RuleVersion, sample, now, now);
        if (evaluation is null)
        {
            FailRun(run, "rule.missing", null, null, [], now);
            return;
        }

        if (!evaluation.Matched)
        {
            var completed = _store.CompleteRuleRun(
                run.OrganizationId,
                run.RuleRunId,
                run.LeaseToken!,
                RuleRunStatuses.NotMatched,
                "conditions_not_matched",
                null,
                null,
                [],
                now);
            if (completed is not null && IsTimeRun(run))
            {
                _store.CompleteTimeTriggerSuccess(
                    run.OrganizationId,
                    run.TriggerId!,
                    run.LeaseToken!,
                    now);
            }

            return;
        }

        var principal = new RbacPrincipal(
            RbacPrincipal.ServiceType,
            rule.AutomationIdentityId,
            null,
            run.OrganizationId);

        // Pre-check every action permission before any side effect so a denied
        // action never leaves earlier action effects behind.
        foreach (var action in evaluation.PlannedActions)
        {
            var projectId = OperationsRuleActionJson.PlannedString(action.Target, "projectId");
            if (!RuleAutomationPolicy.CanPerformAction(
                    _rbac, principal, run.OrganizationId, action.Kind,
                    projectId, out var reasonCode))
            {
                DenyRun(run, rule, action, reasonCode, now);
                return;
            }
        }

        try
        {
            _audit.EnsureAvailable();
        }
        catch (Exception)
        {
            // Audit preflight for the execution events below. If audit is not
            // available, the run fails without attempting side effects.
            FailRun(run, "audit.unavailable", null, null, [], now);
            return;
        }

        var requests = evaluation.PlannedActions
            .Select(action => new RuleRunActionRequest(
                action.Index,
                action.Kind,
                action.Target,
                action.Fields,
                action.Inputs))
            .ToArray();
        var batch = _store.ApplyRuleRunActions(
            run.OrganizationId,
            run.RuleRunId,
            run.LeaseToken!,
            rule.AutomationIdentityId,
            rule.RuleId,
            rule.Version,
            requests,
            now);
        if (batch is null)
        {
            // The claim expired or was fenced by another worker. No side effects
            // were applied and this worker stops without writing run state.
            return;
        }

        if (!batch.Succeeded)
        {
            FailRun(
                run,
                batch.FailureCode ?? "action.failed",
                batch.FailedActionKind,
                batch.FailedOperationId,
                batch.Outcomes,
                now);
            return;
        }

        if (IsTimeRun(run))
        {
            _store.CompleteTimeTriggerSuccess(
                run.OrganizationId,
                run.TriggerId!,
                run.LeaseToken!,
                now);
        }

        foreach (var outcome in batch.Outcomes)
        {
            var executedMetadata = new Dictionary<string, object?>
            {
                ["ruleId"] = rule.RuleId,
                ["version"] = rule.Version,
                ["ruleRunId"] = run.RuleRunId,
                ["actionKind"] = outcome.ActionKind,
                ["outcome"] = "succeeded",
            };
            try
            {
                using var result = JsonDocument.Parse(outcome.ResultJson);
                foreach (var key in new[]
                {
                    "operationId", "workItemId", "projectId", "outboxId",
                    "targetType", "targetId",
                })
                {
                    if (result.RootElement.TryGetProperty(key, out var value)
                        && value.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(value.GetString()))
                    {
                        executedMetadata[key] = value.GetString();
                    }
                }
            }
            catch (JsonException)
            {
            }

            try
            {
                _audit.RecordMandatoryBackground(
                    new OperationsAuditEvent(
                        OperationsAuditEvents.RuleActionExecuted,
                        run.OrganizationId,
                        "execute",
                        "rule_run",
                        run.RuleRunId,
                        executedMetadata),
                    rule.AutomationIdentityId,
                    run.RuleRunId,
                    Delegation(run));
            }
            catch (Exception)
            {
                // The action batch is committed; the run remains succeeded and
                // the failed mandatory audit write is retried by audit tooling.
            }

            if (string.Equals(outcome.ActionKind, "reservation.request", StringComparison.Ordinal)
                && string.Equals(outcome.Status, "succeeded", StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(outcome.TargetId))
            {
                RecordRuleReservationCreated(run, rule, outcome.TargetId!);
            }
        }
    }

    private void RecordRuleReservationCreated(
        RuleRunRecord run,
        RuleRecord rule,
        string reservationSetId)
    {
        try
        {
            var set = _store.GetReservationSet(run.OrganizationId, reservationSetId);
            if (set is null)
            {
                return;
            }

            var metadata = new Dictionary<string, object?>
            {
                ["reservationSetId"] = set.ReservationSetId,
                ["status"] = set.Status,
                ["resourceCount"] = set.Items.Count,
                ["version"] = set.Version,
            };
            if (set.OperationId is not null)
            {
                metadata["operationId"] = set.OperationId;
            }
            if (set.CommitmentId is not null)
            {
                metadata["commitmentId"] = set.CommitmentId;
            }
            if (set.WorkItemId is not null)
            {
                metadata["workItemId"] = set.WorkItemId;
            }

            _audit.RecordMandatoryBackground(
                new OperationsAuditEvent(
                    OperationsAuditEvents.ReservationCreated,
                    run.OrganizationId,
                    "create",
                    "reservation",
                    set.ReservationSetId,
                    metadata),
                rule.AutomationIdentityId,
                run.RuleRunId,
                Delegation(run));
        }
        catch (Exception)
        {
            // The hold is committed; the failed mandatory audit write is
            // retried by audit tooling.
        }
    }

    private void DenyRun(
        RuleRunRecord run,
        RuleRecord rule,
        RuleDryRunPlannedAction action,
        string reasonCode,
        DateTimeOffset now)
    {
        var targetType = OperationsRuleActionJson.TargetTypeFor(action.Kind);
        var targetId = OperationsRuleActionJson.TargetIdFor(action.Kind, action.Target);
        var operationId = OperationsRuleActionJson.ResultString(action.Target, "operationId");
        var workItemId = OperationsRuleActionJson.ResultString(action.Target, "workItemId");
        var projectId = OperationsRuleActionJson.ResultString(action.Target, "projectId");
        var outcome = new RuleRunActionOutcomeRecord(
            action.Index,
            action.Kind,
            "denied",
            targetType,
            targetId,
            reasonCode);
        var metadata = new Dictionary<string, object?>
        {
            ["ruleId"] = rule.RuleId,
            ["version"] = rule.Version,
            ["ruleRunId"] = run.RuleRunId,
            ["actionKind"] = action.Kind,
            ["reasonCode"] = reasonCode,
        };
        if (operationId is not null)
        {
            metadata["operationId"] = operationId;
        }

        if (workItemId is not null)
        {
            metadata["workItemId"] = workItemId;
        }

        if (projectId is not null)
        {
            metadata["projectId"] = projectId;
        }

        if (targetType is not null)
        {
            metadata["targetType"] = targetType;
        }

        if (targetId is not null)
        {
            metadata["targetId"] = targetId;
        }

        try
        {
            _audit.RecordMandatoryBackground(
                new OperationsAuditEvent(
                    OperationsAuditEvents.RuleActionDenied,
                    run.OrganizationId,
                    "execute",
                    "rule_run",
                    run.RuleRunId,
                    metadata),
                rule.AutomationIdentityId,
                run.RuleRunId,
                Delegation(run));
        }
        catch (Exception)
        {
            // The failure state and exception work item still make the denial
            // visible even when audit is unavailable.
        }

        FailRun(
            run,
            "action.denied",
            action.Kind,
            operationId,
            [outcome],
            now,
            deniedMetadata: metadata);
    }

    private void FailRun(
        RuleRunRecord run,
        string failureCode,
        string? actionKind,
        string? operationId,
        IReadOnlyList<RuleRunActionOutcomeRecord> outcomes,
        DateTimeOffset now,
        IReadOnlyDictionary<string, object?>? deniedMetadata = null)
    {
        if (IsTimeRun(run))
        {
            var trigger = _store.GetTrigger(run.OrganizationId, run.TriggerId!);
            if (trigger is null
                || trigger.LeaseExpiresAt is null
                || trigger.LeaseExpiresAt <= now
                || !string.Equals(trigger.LeaseToken, run.LeaseToken, StringComparison.Ordinal))
            {
                return;
            }
        }

        var exceptionWorkItemId = run.ExceptionWorkItemId;
        try
        {
            if (exceptionWorkItemId is null)
            {
                var linkedOperationId = operationId is not null
                    && _store.GetOperation(run.OrganizationId, operationId) is not null
                        ? operationId
                        : null;
                var created = _store.CreateWorkItem(
                    run.OrganizationId,
                    new WorkItemCreateInput(
                        "exception",
                        $"Rule run {run.RuleRunId} failed",
                        $"Rule run {run.RuleRunId} failed with code {failureCode}.",
                        "normal",
                        linkedOperationId,
                        null,
                        null,
                        null,
                        null),
                    new OperationsActor("service", run.AutomationIdentityId),
                    now,
                    writeBusinessEvent: false);
                exceptionWorkItemId = created.Current.WorkItemId;
                _store.SetRuleRunExceptionWorkItem(
                    run.OrganizationId, run.RuleRunId, exceptionWorkItemId, now);
            }
        }
        catch (Exception)
        {
            // The failed run record remains the durable failure state.
        }

        var completed = _store.CompleteRuleRun(
            run.OrganizationId,
            run.RuleRunId,
            run.LeaseToken!,
            RuleRunStatuses.Failed,
            failureCode == "action.denied" ? "action_denied" : "failed",
            failureCode,
            exceptionWorkItemId,
            outcomes,
            now);
        if (completed is not null && IsTimeRun(run))
        {
            _store.CompleteTimeTriggerFailure(
                run.OrganizationId,
                run.TriggerId!,
                run.LeaseToken!,
                failureCode,
                retryable: !string.Equals(
                    failureCode, "action.denied", StringComparison.Ordinal),
                now);
        }

        var failedMetadata = new Dictionary<string, object?>
        {
            ["ruleId"] = run.RuleId,
            ["version"] = run.RuleVersion,
            ["ruleRunId"] = run.RuleRunId,
            ["reasonCode"] = failureCode,
        };
        if (run.TriggerId is not null)
        {
            failedMetadata["triggerId"] = run.TriggerId;
        }

        if (run.EventId is not null)
        {
            failedMetadata["eventId"] = run.EventId;
        }

        if (actionKind is not null)
        {
            failedMetadata["actionKind"] = actionKind;
        }

        if (operationId is not null)
        {
            failedMetadata["operationId"] = operationId;
        }

        try
        {
            _audit.RecordBestEffort(
                new OperationsAuditEvent(
                    OperationsAuditEvents.RuleRunFailed,
                    run.OrganizationId,
                    "execute",
                    "rule_run",
                    run.RuleRunId,
                    failedMetadata),
                "service",
                null,
                run.AutomationIdentityId,
                run.RuleRunId);
        }
        catch (Exception)
        {
        }

        try
        {
            _diagnostics?.InsertDiagnosticOccurrence(
                DiagnosticFactory.CreateEvent(
                    DiagnosticSeverity.Error,
                    DiagnosticCategory.Host,
                    DiagnosticSourceBoundary.HostConductor,
                    "rule.run",
                    "A rule run failed.",
                    code: "rule.run.failed",
                    errorFamily: failureCode,
                    traceId: run.RuleRunId,
                    details: new Dictionary<string, object?>
                    {
                        ["rule_run_id"] = run.RuleRunId,
                        ["rule_id"] = run.RuleId,
                        ["rule_version"] = run.RuleVersion,
                        ["failure_code"] = failureCode,
                        ["event_id"] = run.EventId,
                        ["trigger_id"] = run.TriggerId,
                        ["operation_id"] = operationId,
                        ["exception_work_item_id"] = exceptionWorkItemId,
                    },
                    retryable: true).ToOccurrence(errorFamily: failureCode));
        }
        catch (Exception)
        {
            // A diagnostic write failure never hides the failed rule run.
        }
    }

    private static IReadOnlyList<AuditActorRef> Delegation(RuleRunRecord run) =>
    [
        new AuditActorRef(
            "system",
            run.RuleId,
            Limit($"rule:{run.RuleId}@{run.RuleVersion}:{run.RuleRunId}", 128)),
    ];

    private static string Limit(string value, int max) =>
        value.Length <= max ? value : value[..max];

}
