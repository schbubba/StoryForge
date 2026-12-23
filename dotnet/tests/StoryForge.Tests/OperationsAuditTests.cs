using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web.Operations;
using StoryForge.Core.Users;
using StoryForge.Operations.Audit;

namespace StoryForge.Tests;

/// <summary>
/// Operations audit contract, safe metadata validation, mandatory fail-closed
/// behavior and preservation of the existing audit trail.
/// </summary>
public sealed class OperationsAuditTests
{
    [Fact]
    public void Audit_contract_adds_operations_category_and_keeps_existing_categories()
    {
        Assert.Contains("operations", AuditContract.Categories);
        Assert.Contains(OperationsAuditContract.Category, AuditContract.Categories);
        foreach (var existing in new[]
                 {
                     "authentication",
                     "authorization",
                     "data_access",
                     "projects",
                     "workflows",
                     "agents",
                     "credentials",
                     "deployment",
                     "administration",
                     "system",
                 })
        {
            Assert.Contains(existing, AuditContract.Categories);
        }

        Assert.Equal(
            [
                "operations.definition.published",
                "operations.definition.disabled",
                "operation.created",
                "operation.updated",
                "operation.closed",
                "operation.cancelled",
                "work_item.created",
                "work_item.assigned",
                "work_item.reassigned",
                "work_item.completed",
                "work_item.cancelled",
                "decision.recorded",
                "operation.link.created",
                "operation.link.removed",
                "operation.run.requested",
                "operation.run.dispatched",
                "outbox.dispatch.failed",
                "rule.published",
                "rule.enabled",
                "rule.disabled",
                "trigger.changed",
                "automation.identity.changed",
                "rule.action.executed",
                "rule.action.denied",
                "rule.run.failed",
                "calendar.changed",
                "organization.time_zone.changed",
                "commitment.risk_policy.changed",
                "resource.changed",
                "reservation.created",
                "reservation.changed",
                "reservation.cancelled",
                "integration.connection.changed",
                "integration.grant.changed",
                "integration.endpoint.changed",
                "integration.event.accepted",
                "integration.event.rejected",
                "integration.action.queued",
                "integration.action.succeeded",
                "integration.action.failed",
                "integration.action.unknown",
                "integration.action.exception.resolved",
                "operations.data.exported",
            ],
            OperationsAuditEvents.All);
    }

    [Fact]
    public void Approved_events_validate_and_never_include_unsafe_fields()
    {
        foreach (var eventType in OperationsAuditEvents.All)
        {
            var auditEvent = SampleEvent(eventType);
            var metadata = OperationsAuditContract.Validate(auditEvent);
            Assert.Equal(
                "org_a",
                metadata.GetProperty("organizationId").GetString());
            foreach (var key in auditEvent.Metadata.Keys)
            {
                Assert.True(metadata.TryGetProperty(key, out _), $"{eventType} {key}");
            }

            OperationsAuditContract.ValidateActor(
                auditEvent,
                "human",
                "user_1",
                metadata);
        }
    }

    [Fact]
    public void Contract_rejects_unapproved_events_missing_metadata_and_free_text()
    {
        var created = SampleEvent(OperationsAuditEvents.OperationCreated);
        Assert.Throws<OperationsAuditValidationException>(
            () => OperationsAuditContract.Validate(created with
            {
                EventType = "rule.deleted",
            }));
        Assert.Throws<OperationsAuditValidationException>(
            () => OperationsAuditContract.Validate(created with
            {
                EventType = "operation.deleted",
            }));
        Assert.Throws<OperationsAuditValidationException>(
            () => OperationsAuditContract.Validate(created with
            {
                TargetId = string.Empty,
            }));

        foreach (var (key, value) in new (string, object?)[]
                 {
                     ("note", "call customer"),
                     ("prompt", "summarize the engagement"),
                     ("email", "person@example.com"),
                     ("name", "Jane Doe"),
                     ("title", "Client follow up"),
                     ("description", "Free text description"),
                     ("content", "artifact bytes"),
                     ("secret", "token-value"),
                     ("organizationId", "org_a"),
                 })
        {
            Assert.Throws<OperationsAuditValidationException>(
                () => OperationsAuditContract.Validate(WithMetadata(created, key, value)));
        }

        Assert.Throws<OperationsAuditValidationException>(
            () => OperationsAuditContract.Validate(WithMetadata(
                created,
                "state",
                "in progress with notes")));
        Assert.Throws<OperationsAuditValidationException>(
            () => OperationsAuditContract.Validate(WithMetadata(
                created,
                "operationTypeKey",
                "engagement\nnext line")));
        Assert.Throws<OperationsAuditValidationException>(
            () => OperationsAuditContract.Validate(WithMetadata(
                created,
                "state",
                new { text = "nested" })));

        var missing = new Dictionary<string, object?>(created.Metadata);
        missing.Remove("operationTypeKey");
        Assert.Throws<OperationsAuditValidationException>(
            () => OperationsAuditContract.Validate(created with { Metadata = missing }));

        var updated = SampleEvent(OperationsAuditEvents.OperationUpdated);
        Assert.Throws<OperationsAuditValidationException>(
            () => OperationsAuditContract.Validate(WithMetadata(
                updated,
                "changedFields",
                new[] { "title with spaces" })));
        var emptyChanged = new Dictionary<string, object?>(updated.Metadata)
        {
            ["changedFields"] = Array.Empty<string>(),
        };
        Assert.Throws<OperationsAuditValidationException>(
            () => OperationsAuditContract.Validate(updated with { Metadata = emptyChanged }));

        var closed = SampleEvent(OperationsAuditEvents.OperationClosed);
        var closedWithoutOutcome = new Dictionary<string, object?>(closed.Metadata);
        closedWithoutOutcome.Remove("state");
        Assert.Throws<OperationsAuditValidationException>(
            () => OperationsAuditContract.Validate(closed with
            {
                Metadata = closedWithoutOutcome,
            }));
        var onlyPriorState = new Dictionary<string, object?>(updated.Metadata);
        onlyPriorState.Remove("newState");
        Assert.Throws<OperationsAuditValidationException>(
            () => OperationsAuditContract.Validate(updated with
            {
                Metadata = onlyPriorState,
            }));

        var workItem = SampleEvent(OperationsAuditEvents.WorkItemCreated);
        Assert.Throws<OperationsAuditValidationException>(
            () => OperationsAuditContract.Validate(WithMetadata(
                workItem,
                "assigneeType",
                "external_person")));
        var definition = SampleEvent(OperationsAuditEvents.OperationsDefinitionPublished);
        Assert.Throws<OperationsAuditValidationException>(
            () => OperationsAuditContract.Validate(WithMetadata(
                definition,
                "definitionKind",
                "engagement")));
        var decision = SampleEvent(OperationsAuditEvents.DecisionRecorded);
        Assert.Throws<OperationsAuditValidationException>(
            () => OperationsAuditContract.Validate(WithMetadata(
                decision,
                "outcome",
                "maybe")));
        var link = SampleEvent(OperationsAuditEvents.OperationLinkCreated);
        Assert.Throws<OperationsAuditValidationException>(
            () => OperationsAuditContract.Validate(WithMetadata(
                link,
                "targetType",
                "external_system")));
    }

    [Fact]
    public void Decision_audit_requires_human_actor_equal_to_the_decider()
    {
        var decision = SampleEvent(OperationsAuditEvents.DecisionRecorded);
        var metadata = OperationsAuditContract.Validate(decision);

        Assert.Throws<OperationsAuditValidationException>(
            () => OperationsAuditContract.ValidateActor(
                decision,
                "service",
                "user_1",
                metadata));
        Assert.Throws<OperationsAuditValidationException>(
            () => OperationsAuditContract.ValidateActor(
                decision,
                "human",
                "user_2",
                metadata));
        Assert.Throws<OperationsAuditValidationException>(
            () => OperationsAuditContract.ValidateActor(
                decision,
                "human",
                null,
                metadata));
        OperationsAuditContract.ValidateActor(decision, "human", "user_1", metadata);
    }

    [Fact]
    public void Mandatory_operations_event_records_category_safe_metadata_and_preserves_chain()
    {
        using var data = new TempDirectory();
        var store = new AuditStore(Path.Combine(data.Path, "audit.db"));
        var trail = new AuditTrail(new AuditService(store), data.Path);
        trail.Record(new AuditEventSubmission(
            AuditContract.SchemaVersion,
            null,
            "project.created",
            "projects",
            DateTimeOffset.UtcNow,
            "success",
            "info",
            new AuditActorRef("human", null, "owner"),
            null,
            new AuditTargetRef("project", "proj_1"),
            "create",
            null,
            null,
            new AuditSourceRef(AuditService.HostProducer)));

        var recorder = new OperationsAuditRecorder(trail);
        Assert.Null(recorder.Preflight());
        var context = OwnerContext("req-operations-1");
        context.Request.Headers["X-Correlation-Id"] = "corr-operations-1";
        recorder.RecordMandatory(
            context,
            SampleEvent(OperationsAuditEvents.OperationCreated));

        var query = store.Query(new AuditQuery(Category: "operations", Limit: 10));
        var item = Assert.Single(query.Items);
        Assert.Equal("operations", item.Category);
        Assert.Equal(OperationsAuditEvents.OperationCreated, item.EventType);
        Assert.Equal("human", item.Actor.Type);
        Assert.Equal("req-operations-1", item.Source.RequestId);
        Assert.Equal("corr-operations-1", item.Source.CorrelationId);
        Assert.Equal("op_1", item.Target?.Id);
        Assert.Equal("org_a", item.Metadata.GetProperty("organizationId").GetString());
        Assert.Equal("engagement", item.Metadata.GetProperty("operationTypeKey").GetString());
        Assert.Equal(1L, item.Metadata.GetProperty("typeVersion").GetInt64());

        var decisionContext = HumanContext(
            "User One",
            "user_1",
            "req-operations-2");
        recorder.RecordMandatory(
            decisionContext,
            SampleEvent(OperationsAuditEvents.DecisionRecorded));
        var decision = store.Query(new AuditQuery(
            EventType: OperationsAuditEvents.DecisionRecorded,
            Limit: 10));
        var decisionItem = Assert.Single(decision.Items);
        Assert.Equal("human", decisionItem.Actor.Type);
        Assert.Equal("user_1", decisionItem.Metadata.GetProperty("deciderUserId").GetString());
        Assert.Equal("approved", decisionItem.Metadata.GetProperty("outcome").GetString());
        Assert.DoesNotContain("note", decisionItem.Metadata.GetRawText(), StringComparison.OrdinalIgnoreCase);

        Assert.Equal(3, store.Query(new AuditQuery(Limit: 10)).Count);
        var integrity = store.VerifyIntegrity();
        Assert.True(integrity.Valid, integrity.Failure);
        Assert.True(File.Exists(Path.Combine(data.Path, "audit-outbox.ndjson")) is false);
    }

    [Fact]
    public void Mandatory_audit_fails_closed_when_no_audit_is_configured()
    {
        var recorder = new OperationsAuditRecorder(null);
        var preflight = recorder.Preflight();
        Assert.NotNull(preflight);
        var response = ExecuteAsync(preflight!);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, response.Status);

        var rolledBack = false;
        Assert.Throws<AuditUnavailableException>(() => recorder.RecordMandatory(
            OwnerContext("req-unavailable"),
            SampleEvent(OperationsAuditEvents.OperationCreated),
            () => rolledBack = true));
        Assert.True(rolledBack);
    }

    [Fact]
    public void Mandatory_audit_rolls_back_when_store_and_outbox_both_fail()
    {
        using var data = new TempDirectory();
        var database = Path.Combine(data.Path, "audit.db");
        var trail = new AuditTrail(new AuditService(new AuditStore(database)), data.Path);
        var recorder = new OperationsAuditRecorder(trail);
        Directory.CreateDirectory(Path.Combine(data.Path, "audit-outbox.ndjson"));
        File.Move(database, database + ".bak");
        Directory.CreateDirectory(database);

        var rolledBack = false;
        Assert.Throws<AuditUnavailableException>(() => recorder.RecordMandatory(
            OwnerContext("req-fail-closed"),
            SampleEvent(OperationsAuditEvents.OperationCreated),
            () => rolledBack = true));
        Assert.True(rolledBack);
    }

    [Fact]
    public void Mandatory_audit_spools_durably_when_the_store_fails_after_preflight()
    {
        using var data = new TempDirectory();
        var database = Path.Combine(data.Path, "audit.db");
        var trail = new AuditTrail(new AuditService(new AuditStore(database)), data.Path);
        var recorder = new OperationsAuditRecorder(trail);
        Assert.Null(recorder.Preflight());
        File.Move(database, database + ".bak");
        Directory.CreateDirectory(database);

        var rolledBack = false;
        recorder.RecordMandatory(
            OwnerContext("req-spool"),
            SampleEvent(OperationsAuditEvents.OperationCreated),
            () => rolledBack = true);

        Assert.False(rolledBack);
        var outbox = Path.Combine(data.Path, "audit-outbox.ndjson");
        Assert.True(File.Exists(outbox));
        var line = Assert.Single(File.ReadAllLines(outbox));
        using var document = JsonDocument.Parse(line);
        Assert.Equal(
            OperationsAuditEvents.OperationCreated,
            document.RootElement.GetProperty("eventType").GetString());
        Assert.Equal("operations", document.RootElement.GetProperty("category").GetString());
    }

    private static OperationsAuditEvent WithMetadata(
        OperationsAuditEvent auditEvent,
        string key,
        object? value)
    {
        var metadata = new Dictionary<string, object?>(auditEvent.Metadata)
        {
            [key] = value,
        };
        return auditEvent with { Metadata = metadata };
    }

    private static OperationsAuditEvent SampleEvent(string eventType) =>
        eventType switch
        {
            OperationsAuditEvents.OperationsDefinitionPublished => new(
                eventType,
                "org_a",
                "publish",
                "operations_definition",
                "operation_type:engagement",
                new Dictionary<string, object?>
                {
                    ["definitionKind"] = "operation_type",
                    ["typeKey"] = "engagement",
                    ["version"] = 1,
                    ["state"] = "published",
                }),
            OperationsAuditEvents.OperationsDefinitionDisabled => new(
                eventType,
                "org_a",
                "disable",
                "operations_definition",
                "record_type:client",
                new Dictionary<string, object?>
                {
                    ["definitionKind"] = "record_type",
                    ["typeKey"] = "client",
                    ["version"] = 2,
                    ["priorState"] = "published",
                    ["newState"] = "disabled",
                }),
            OperationsAuditEvents.OperationCreated => new(
                eventType,
                "org_a",
                "create",
                "operation",
                "op_1",
                new Dictionary<string, object?>
                {
                    ["operationId"] = "op_1",
                    ["operationTypeKey"] = "engagement",
                    ["typeVersion"] = 1,
                    ["state"] = "open",
                }),
            OperationsAuditEvents.OperationUpdated => new(
                eventType,
                "org_a",
                "update",
                "operation",
                "op_1",
                new Dictionary<string, object?>
                {
                    ["operationId"] = "op_1",
                    ["changedFields"] = new[] { "state" },
                    ["priorState"] = "open",
                    ["newState"] = "in_progress",
                }),
            OperationsAuditEvents.OperationClosed => new(
                eventType,
                "org_a",
                "close",
                "operation",
                "op_1",
                new Dictionary<string, object?>
                {
                    ["operationId"] = "op_1",
                    ["priorState"] = "in_progress",
                    ["state"] = "closed",
                }),
            OperationsAuditEvents.OperationCancelled => new(
                eventType,
                "org_a",
                "cancel",
                "operation",
                "op_1",
                new Dictionary<string, object?>
                {
                    ["operationId"] = "op_1",
                    ["priorState"] = "open",
                    ["reasonCode"] = "duplicate_request",
                }),
            OperationsAuditEvents.WorkItemCreated => new(
                eventType,
                "org_a",
                "create",
                "work_item",
                "wi_1",
                new Dictionary<string, object?>
                {
                    ["workItemId"] = "wi_1",
                    ["operationId"] = "op_1",
                    ["kind"] = "task",
                    ["state"] = "open",
                    ["queueId"] = "queue_intake",
                    ["assigneeType"] = "person",
                    ["assigneeId"] = "user_1",
                }),
            OperationsAuditEvents.WorkItemAssigned => new(
                eventType,
                "org_a",
                "assign",
                "work_item",
                "wi_1",
                new Dictionary<string, object?>
                {
                    ["workItemId"] = "wi_1",
                    ["operationId"] = "op_1",
                    ["assigneeType"] = "person",
                    ["assigneeId"] = "user_1",
                    ["priorState"] = "open",
                    ["newState"] = "assigned",
                }),
            OperationsAuditEvents.WorkItemReassigned => new(
                eventType,
                "org_a",
                "reassign",
                "work_item",
                "wi_1",
                new Dictionary<string, object?>
                {
                    ["workItemId"] = "wi_1",
                    ["operationId"] = "op_1",
                    ["priorAssigneeType"] = "person",
                    ["priorAssigneeId"] = "user_1",
                    ["assigneeType"] = "team",
                    ["assigneeId"] = "team_1",
                    ["state"] = "assigned",
                }),
            OperationsAuditEvents.WorkItemCompleted => new(
                eventType,
                "org_a",
                "complete",
                "work_item",
                "wi_1",
                new Dictionary<string, object?>
                {
                    ["workItemId"] = "wi_1",
                    ["operationId"] = "op_1",
                    ["criteriaKinds"] = new[] { "checklist" },
                    ["state"] = "done",
                }),
            OperationsAuditEvents.WorkItemCancelled => new(
                eventType,
                "org_a",
                "cancel",
                "work_item",
                "wi_1",
                new Dictionary<string, object?>
                {
                    ["workItemId"] = "wi_1",
                    ["operationId"] = "op_1",
                    ["priorState"] = "open",
                    ["reasonCode"] = "no_longer_needed",
                }),
            OperationsAuditEvents.DecisionRecorded => new(
                eventType,
                "org_a",
                "record",
                "decision",
                "dec_1",
                new Dictionary<string, object?>
                {
                    ["decisionId"] = "dec_1",
                    ["workItemId"] = "wi_1",
                    ["operationId"] = "op_1",
                    ["outcome"] = "approved",
                    ["deciderUserId"] = "user_1",
                }),
            OperationsAuditEvents.OperationLinkCreated => new(
                eventType,
                "org_a",
                "link",
                "operation_link",
                "link_1",
                new Dictionary<string, object?>
                {
                    ["linkId"] = "link_1",
                    ["sourceType"] = "operation",
                    ["sourceId"] = "op_1",
                    ["targetType"] = "project",
                    ["targetId"] = "proj_1",
                    ["relation"] = "primary_project",
                }),
            OperationsAuditEvents.OperationLinkRemoved => new(
                eventType,
                "org_a",
                "unlink",
                "operation_link",
                "link_1",
                new Dictionary<string, object?>
                {
                    ["linkId"] = "link_1",
                    ["sourceType"] = "operation",
                    ["sourceId"] = "op_1",
                    ["targetType"] = "project",
                    ["targetId"] = "proj_1",
                    ["relation"] = "primary_project",
                    ["reasonCode"] = "unlinked_by_user",
                }),
            OperationsAuditEvents.OperationRunRequested => new(
                eventType,
                "org_a",
                "request_run",
                "outbox_run",
                "outbox_1",
                new Dictionary<string, object?>
                {
                    ["outboxId"] = "outbox_1",
                    ["sourceType"] = "work_item",
                    ["sourceId"] = "wi_1",
                    ["projectId"] = "proj_1",
                    ["workflowId"] = "example-story",
                    ["workflowVersion"] = "1.0.0",
                    ["requestKey"] = "request_1",
                    ["operationId"] = "op_1",
                    ["workItemId"] = "wi_1",
                }),
            OperationsAuditEvents.OperationRunDispatched => new(
                eventType,
                "org_a",
                "dispatch",
                "outbox_run",
                "outbox_1",
                new Dictionary<string, object?>
                {
                    ["outboxId"] = "outbox_1",
                    ["runId"] = "run_1",
                    ["requestKey"] = "request_1",
                    ["workflowId"] = "example-story",
                    ["workflowVersion"] = "1.0.0",
                    ["sourceType"] = "work_item",
                    ["sourceId"] = "wi_1",
                    ["operationId"] = "op_1",
                    ["workItemId"] = "wi_1",
                }),
            OperationsAuditEvents.OutboxDispatchFailed => new(
                eventType,
                "org_a",
                "dispatch",
                "outbox_run",
                "outbox_1",
                new Dictionary<string, object?>
                {
                    ["outboxId"] = "outbox_1",
                    ["sourceType"] = "work_item",
                    ["sourceId"] = "wi_1",
                    ["reasonCode"] = "dispatch.not_found",
                    ["operationId"] = "op_1",
                    ["workItemId"] = "wi_1",
                    ["workflowId"] = "example-story",
                    ["workflowVersion"] = "1.0.0",
                    ["requestKey"] = "request_1",
                }),
            OperationsAuditEvents.RulePublished => new(
                eventType,
                "org_a",
                "publish",
                "rule",
                "rule_1",
                new Dictionary<string, object?>
                {
                    ["ruleId"] = "rule_1",
                    ["version"] = 1,
                    ["triggerKind"] = "event",
                    ["actionKinds"] = new[] { "work_item.create" },
                    ["automationIdentityId"] = "svc_1",
                }),
            OperationsAuditEvents.RuleEnabled => new(
                eventType,
                "org_a",
                "enable",
                "rule",
                "rule_1",
                new Dictionary<string, object?>
                {
                    ["ruleId"] = "rule_1",
                    ["version"] = 1,
                    ["automationIdentityId"] = "svc_1",
                    ["state"] = "enabled",
                }),
            OperationsAuditEvents.RuleDisabled => new(
                eventType,
                "org_a",
                "disable",
                "rule",
                "rule_1",
                new Dictionary<string, object?>
                {
                    ["ruleId"] = "rule_1",
                    ["version"] = 1,
                    ["priorState"] = "enabled",
                    ["newState"] = "disabled",
                }),
            OperationsAuditEvents.TriggerChanged => new(
                eventType,
                "org_a",
                "change",
                "trigger",
                "trg_1",
                new Dictionary<string, object?>
                {
                    ["triggerId"] = "trg_1",
                    ["ruleId"] = "rule_1",
                    ["version"] = 1,
                    ["triggerKind"] = "event",
                    ["changedFields"] = new[] { "retry" },
                }),
            OperationsAuditEvents.AutomationIdentityChanged => new(
                eventType,
                "org_a",
                "designate",
                "automation_identity",
                "svc_1",
                new Dictionary<string, object?>
                {
                    ["state"] = "changed",
                    ["priorIdentityId"] = "svc_old",
                    ["newIdentityId"] = "svc_1",
                }),
            OperationsAuditEvents.RuleActionExecuted => new(
                eventType,
                "org_a",
                "execute",
                "rule_run",
                "rrun_1",
                new Dictionary<string, object?>
                {
                    ["ruleId"] = "rule_1",
                    ["version"] = 1,
                    ["ruleRunId"] = "rrun_1",
                    ["actionKind"] = "work_item.create",
                    ["outcome"] = "succeeded",
                    ["workItemId"] = "wi_1",
                }),
            OperationsAuditEvents.RuleActionDenied => new(
                eventType,
                "org_a",
                "execute",
                "rule_run",
                "rrun_1",
                new Dictionary<string, object?>
                {
                    ["ruleId"] = "rule_1",
                    ["version"] = 1,
                    ["ruleRunId"] = "rrun_1",
                    ["actionKind"] = "operation.transition",
                    ["reasonCode"] = "permission.denied",
                }),
            OperationsAuditEvents.RuleRunFailed => new(
                eventType,
                "org_a",
                "execute",
                "rule_run",
                "rrun_1",
                new Dictionary<string, object?>
                {
                    ["ruleId"] = "rule_1",
                    ["version"] = 1,
                    ["ruleRunId"] = "rrun_1",
                    ["reasonCode"] = "action.denied",
                    ["actionKind"] = "operation.transition",
                }),
            OperationsAuditEvents.CalendarChanged => new(
                eventType,
                "org_a",
                "update",
                "calendar",
                "cal_1",
                new Dictionary<string, object?>
                {
                    ["calendarId"] = "cal_1",
                    ["changeType"] = "updated",
                    ["timeZone"] = "America/New_York",
                    ["changedFields"] = new[] { "weeklyWindows" },
                }),
            OperationsAuditEvents.OrganizationTimeZoneChanged => new(
                eventType,
                "org_a",
                "change",
                "organization_time_zone",
                "org_a",
                new Dictionary<string, object?>
                {
                    ["priorTimeZone"] = "UTC",
                    ["timeZone"] = "America/New_York",
                }),
            OperationsAuditEvents.CommitmentRiskPolicyChanged => new(
                eventType,
                "org_a",
                "change",
                "commitment_risk_policy",
                "default",
                new Dictionary<string, object?>
                {
                    ["operationTypeKey"] = "default",
                    ["atRiskLeadSeconds"] = 3600,
                    ["requireIncompleteWork"] = false,
                    ["changedFields"] = new[] { "atRiskLeadSeconds" },
                }),
            OperationsAuditEvents.ResourceChanged => new(
                eventType,
                "org_a",
                "create",
                "resource",
                "res_1",
                new Dictionary<string, object?>
                {
                    ["resourceId"] = "res_1",
                    ["resourceTypeId"] = "rtype_1",
                    ["changeType"] = "created",
                    ["capacityShape"] = "calendar_time",
                    ["changedFields"] = new[] { "created" },
                    ["version"] = 1,
                }),
            OperationsAuditEvents.ReservationCreated => new(
                eventType,
                "org_a",
                "create",
                "reservation",
                "rset_1",
                new Dictionary<string, object?>
                {
                    ["reservationSetId"] = "rset_1",
                    ["status"] = "held",
                    ["resourceCount"] = 1,
                    ["version"] = 1,
                }),
            OperationsAuditEvents.ReservationChanged => new(
                eventType,
                "org_a",
                "confirm",
                "reservation",
                "rset_1",
                new Dictionary<string, object?>
                {
                    ["reservationSetId"] = "rset_1",
                    ["priorStatus"] = "held",
                    ["newStatus"] = "confirmed",
                    ["changeType"] = "confirmed",
                    ["version"] = 2,
                }),
            OperationsAuditEvents.ReservationCancelled => new(
                eventType,
                "org_a",
                "cancel",
                "reservation",
                "rset_1",
                new Dictionary<string, object?>
                {
                    ["reservationSetId"] = "rset_1",
                    ["priorStatus"] = "confirmed",
                    ["status"] = "cancelled",
                    ["reasonCode"] = "customer_request",
                    ["version"] = 3,
                }),
            OperationsAuditEvents.IntegrationConnectionChanged => new(
                eventType, "org_a", "create", "integration_connection", "conn_1",
                new Dictionary<string, object?>
                {
                    ["connectionId"] = "conn_1",
                    ["changeType"] = "created",
                    ["adapterKind"] = "webhook",
                    ["changedFields"] = new[] { "name" },
                    ["version"] = 1,
                }),
            OperationsAuditEvents.IntegrationGrantChanged => new(
                eventType, "org_a", "create", "integration_grant", "grant_1",
                new Dictionary<string, object?>
                {
                    ["grantId"] = "grant_1",
                    ["connectionId"] = "conn_1",
                    ["changeType"] = "created",
                    ["granteeType"] = "rule",
                    ["granteeId"] = "rule_1",
                    ["changedFields"] = new[] { "operations" },
                    ["version"] = 1,
                }),
            OperationsAuditEvents.IntegrationEndpointChanged => new(
                eventType, "org_a", "create", "integration_endpoint", "inend_1",
                new Dictionary<string, object?>
                {
                    ["endpointId"] = "inend_1",
                    ["connectionId"] = "conn_1",
                    ["changeType"] = "created",
                    ["mappingType"] = "work_item.create",
                    ["changedFields"] = new[] { "name" },
                    ["version"] = 1,
                }),
            OperationsAuditEvents.IntegrationEventAccepted => new(
                eventType, "org_a", "receive", "integration_endpoint", "inend_1",
                new Dictionary<string, object?>
                {
                    ["endpointId"] = "inend_1",
                    ["connectionId"] = "conn_1",
                    ["receiptId"] = "inrcpt_1",
                    ["outcome"] = "accepted",
                    ["providerEventId"] = "evt_provider_1",
                    ["businessEventId"] = "evt_1",
                    ["mappingType"] = "work_item.create",
                }),
            OperationsAuditEvents.IntegrationEventRejected => new(
                eventType, "org_a", "receive", "integration_endpoint", "inend_1",
                new Dictionary<string, object?>
                {
                    ["reasonCode"] = "signature.invalid",
                    ["endpointId"] = "inend_1",
                    ["connectionId"] = "conn_1",
                    ["receiptId"] = "inrcpt_2",
                }),
            OperationsAuditEvents.IntegrationActionQueued => new(
                eventType, "org_a", "queue", "integration_action", "iact_1",
                new Dictionary<string, object?>
                {
                    ["actionId"] = "iact_1",
                    ["connectionId"] = "conn_1",
                    ["operation"] = "notification.deliver",
                    ["idempotencyKey"] = "notif:cond:work_item:wi_1",
                    ["ruleId"] = "rule_1",
                    ["sourceType"] = "business_event",
                    ["sourceId"] = "wi_1",
                }),
            OperationsAuditEvents.IntegrationActionSucceeded => new(
                eventType, "org_a", "execute", "integration_action", "iact_1",
                new Dictionary<string, object?>
                {
                    ["actionId"] = "iact_1",
                    ["connectionId"] = "conn_1",
                    ["operation"] = "notification.deliver",
                    ["attempts"] = 1,
                    ["externalId"] = "ext_1",
                    ["freshnessAt"] = "2026-12-23T00:00:00Z",
                    ["responseStatus"] = 200,
                }),
            OperationsAuditEvents.IntegrationActionFailed => new(
                eventType, "org_a", "execute", "integration_action", "iact_1",
                new Dictionary<string, object?>
                {
                    ["actionId"] = "iact_1",
                    ["connectionId"] = "conn_1",
                    ["operation"] = "notification.deliver",
                    ["reasonCode"] = "provider.unavailable",
                    ["attempts"] = 2,
                    ["final"] = "false",
                }),
            OperationsAuditEvents.IntegrationActionUnknown => new(
                eventType, "org_a", "execute", "integration_action", "iact_1",
                new Dictionary<string, object?>
                {
                    ["actionId"] = "iact_1",
                    ["connectionId"] = "conn_1",
                    ["operation"] = "notification.deliver",
                    ["reasonCode"] = "timeout",
                    ["exceptionWorkItemId"] = "wi_exc_1",
                    ["attempts"] = 1,
                }),
            OperationsAuditEvents.IntegrationActionExceptionResolved => new(
                eventType, "org_a", "resolve", "integration_exception", "iexc_1",
                new Dictionary<string, object?>
                {
                    ["exceptionId"] = "iexc_1",
                    ["actionId"] = "iact_1",
                    ["workItemId"] = "wi_exc_1",
                    ["resolutionCode"] = "acknowledged",
                }),
            OperationsAuditEvents.OperationsDataExported => new(
                eventType, "org_a", "export", "operations_data", "work_items",
                new Dictionary<string, object?>
                {
                    ["dataset"] = "work_items",
                    ["format"] = "csv",
                    ["rowCount"] = 2,
                    ["truncated"] = false,
                    ["limit"] = 1000,
                }),
            _ => throw new InvalidOperationException(
                $"No sample event for '{eventType}'."),
        };

    private static DefaultHttpContext OwnerContext(string requestId) =>
        HumanContext("Owner", UserIds.LocalOwner, requestId);

    private static DefaultHttpContext HumanContext(
        string displayName,
        string userId,
        string requestId)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/operations";
        context.Request.Headers["X-Request-Id"] = requestId;
        context.Items["storivara.identity"] = new AuthIdentity(
            displayName,
            SecurityService.AllScopes,
            "user",
            null,
            null,
            userId,
            displayName);
        return context;
    }

    private static (int Status, string ContentType, string Body) ExecuteAsync(IResult result)
    {
        using var services = new ServiceCollection()
            .AddLogging()
            .AddOptions()
            .BuildServiceProvider();
        var context = new DefaultHttpContext
        {
            RequestServices = services,
        };
        context.Request.Headers["X-Request-Id"] = "trace-unavailable";
        context.Response.Body = new MemoryStream();
        result.ExecuteAsync(context).GetAwaiter().GetResult();
        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body);
        return (
            context.Response.StatusCode,
            context.Response.ContentType ?? string.Empty,
            reader.ReadToEnd());
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-operations-audit-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
