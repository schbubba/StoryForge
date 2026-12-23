using System.Globalization;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed record OperationsMigrationRecord(
    int Version,
    string Name,
    DateTimeOffset AppliedAt);

public sealed record OperationsIdempotencyRecord(
    string OrganizationId,
    string IdempotencyKey,
    string RequestFingerprint,
    int ResponseStatus,
    string? ResponseContentType,
    string? ResponseLocation,
    string? ResponseBody,
    string? ResourceId,
    DateTimeOffset CreatedAt);

/// <summary>
/// The only writer of operations.db. Connections stay private so every migration,
/// read and write goes through this store and carries an organization scope.
/// </summary>
public sealed partial class OperationsStore
{
    private sealed record Migration(int Version, string Name, string Sql);

    private static readonly Migration[] Migrations =
    [
        new(
            1,
            "operations_foundation",
            """
            CREATE TABLE IF NOT EXISTS operations_idempotency_keys (
                organization_id TEXT NOT NULL,
                idempotency_key TEXT NOT NULL,
                request_fingerprint TEXT NOT NULL,
                response_status INTEGER NOT NULL,
                response_content_type TEXT NULL,
                response_location TEXT NULL,
                response_body TEXT NULL,
                resource_id TEXT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, idempotency_key)
            );
            CREATE INDEX IF NOT EXISTS operations_idempotency_keys_created_at
                ON operations_idempotency_keys (created_at);
            """),
        new(
            2,
            "operations_definitions_and_core",
            """
            CREATE TABLE IF NOT EXISTS operation_type_versions (
                organization_id TEXT NOT NULL,
                type_key TEXT NOT NULL,
                version INTEGER NOT NULL CHECK (version > 0),
                label TEXT NOT NULL,
                description TEXT NULL,
                schema_json TEXT NOT NULL,
                state TEXT NOT NULL CHECK (state IN ('draft', 'published', 'disabled')),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                published_at TEXT NULL,
                disabled_at TEXT NULL,
                PRIMARY KEY (organization_id, type_key, version)
            );
            CREATE INDEX IF NOT EXISTS operation_type_versions_org_state
                ON operation_type_versions (organization_id, state, type_key, version);
            CREATE TRIGGER IF NOT EXISTS operation_type_versions_published_immutable
            BEFORE UPDATE OF label, description, schema_json ON operation_type_versions
            WHEN OLD.published_at IS NOT NULL
            BEGIN
                SELECT RAISE(ABORT, 'published operation type version is immutable');
            END;

            CREATE TABLE IF NOT EXISTS record_type_versions (
                organization_id TEXT NOT NULL,
                type_key TEXT NOT NULL,
                version INTEGER NOT NULL CHECK (version > 0),
                label TEXT NOT NULL,
                description TEXT NULL,
                schema_json TEXT NOT NULL,
                state TEXT NOT NULL CHECK (state IN ('draft', 'published', 'disabled')),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                published_at TEXT NULL,
                disabled_at TEXT NULL,
                PRIMARY KEY (organization_id, type_key, version)
            );
            CREATE INDEX IF NOT EXISTS record_type_versions_org_state
                ON record_type_versions (organization_id, state, type_key, version);
            CREATE TRIGGER IF NOT EXISTS record_type_versions_published_immutable
            BEFORE UPDATE OF label, description, schema_json ON record_type_versions
            WHEN OLD.published_at IS NOT NULL
            BEGIN
                SELECT RAISE(ABORT, 'published record type version is immutable');
            END;

            CREATE TABLE IF NOT EXISTS operations (
                operation_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                operation_type_key TEXT NOT NULL,
                operation_type_version INTEGER NOT NULL,
                title TEXT NOT NULL,
                description TEXT NULL,
                state TEXT NOT NULL,
                priority TEXT NOT NULL,
                coordinator_user_id TEXT NULL,
                party_id TEXT NULL,
                fields_json TEXT NOT NULL,
                outcome_code TEXT NULL,
                cancellation_reason_code TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                closed_at TEXT NULL,
                cancelled_at TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS operations_org_updated
                ON operations (organization_id, updated_at DESC, operation_id);
            CREATE INDEX IF NOT EXISTS operations_org_state
                ON operations (organization_id, state, operation_type_key);

            CREATE TABLE IF NOT EXISTS operation_links (
                organization_id TEXT NOT NULL,
                link_id TEXT NOT NULL,
                operation_id TEXT NOT NULL,
                source_type TEXT NOT NULL,
                source_id TEXT NOT NULL,
                target_type TEXT NOT NULL,
                target_id TEXT NOT NULL,
                relation TEXT NOT NULL,
                created_by_user_id TEXT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, link_id),
                UNIQUE (organization_id, operation_id, target_type, target_id, relation)
            );
            CREATE INDEX IF NOT EXISTS operation_links_org_operation
                ON operation_links (organization_id, operation_id, created_at, link_id);

            CREATE TABLE IF NOT EXISTS operation_timeline (
                sequence INTEGER PRIMARY KEY AUTOINCREMENT,
                timeline_id TEXT NOT NULL UNIQUE,
                organization_id TEXT NOT NULL,
                operation_id TEXT NULL,
                entity_type TEXT NOT NULL,
                entity_id TEXT NOT NULL,
                event_type TEXT NOT NULL,
                actor_type TEXT NOT NULL,
                actor_id TEXT NULL,
                summary_code TEXT NOT NULL,
                metadata_json TEXT NOT NULL,
                occurred_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS operation_timeline_org_operation
                ON operation_timeline (organization_id, operation_id, sequence);

            CREATE TABLE IF NOT EXISTS parties (
                party_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                display_name TEXT NOT NULL,
                kind TEXT NOT NULL CHECK (kind IN ('person', 'organization')),
                contact_reference TEXT NULL,
                linked_record_id TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS parties_org_name
                ON parties (organization_id, display_name, party_id);

            CREATE TABLE IF NOT EXISTS records (
                record_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                record_type_key TEXT NOT NULL,
                record_type_version INTEGER NOT NULL,
                operation_id TEXT NOT NULL,
                state TEXT NOT NULL,
                fields_json TEXT NOT NULL,
                owner_user_id TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS records_org_operation
                ON records (organization_id, operation_id, updated_at DESC, record_id);
            CREATE INDEX IF NOT EXISTS records_org_type
                ON records (organization_id, record_type_key, record_type_version);

            CREATE TABLE IF NOT EXISTS record_relations (
                organization_id TEXT NOT NULL,
                record_id TEXT NOT NULL,
                relation_name TEXT NOT NULL,
                target_type TEXT NOT NULL,
                target_id TEXT NOT NULL,
                target_type_key TEXT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, record_id, relation_name, target_type, target_id)
            );
            CREATE INDEX IF NOT EXISTS record_relations_org_target
                ON record_relations (organization_id, target_type, target_id);

            CREATE TABLE IF NOT EXISTS record_index (
                organization_id TEXT NOT NULL,
                record_id TEXT NOT NULL,
                field_name TEXT NOT NULL,
                value_text TEXT NOT NULL,
                PRIMARY KEY (organization_id, record_id, field_name)
            );
            CREATE INDEX IF NOT EXISTS record_index_org_field
                ON record_index (organization_id, field_name, value_text, record_id);

            CREATE TABLE IF NOT EXISTS commitments (
                commitment_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                operation_id TEXT NOT NULL,
                kind TEXT NOT NULL,
                title TEXT NULL,
                due_at TEXT NULL,
                service_window_start TEXT NULL,
                service_window_end TEXT NULL,
                time_zone TEXT NOT NULL,
                responsible_party_id TEXT NULL,
                state TEXT NOT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                fulfilled_at TEXT NULL,
                cancelled_at TEXT NULL,
                cancellation_reason_code TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS commitments_org_operation
                ON commitments (organization_id, operation_id, created_at, commitment_id);
            CREATE INDEX IF NOT EXISTS commitments_org_state
                ON commitments (organization_id, state, due_at);
            """),
        new(
            3,
            "operations_teams_queues_work_items",
            """
            CREATE TABLE IF NOT EXISTS teams (
                team_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                name TEXT NOT NULL,
                description TEXT NULL,
                status TEXT NOT NULL CHECK (status IN ('active', 'disabled')),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                disabled_at TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS teams_org_status
                ON teams (organization_id, status, name, team_id);
            CREATE TABLE IF NOT EXISTS team_members (
                organization_id TEXT NOT NULL,
                team_id TEXT NOT NULL,
                user_id TEXT NOT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, team_id, user_id)
            );
            CREATE TABLE IF NOT EXISTS queues (
                queue_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                name TEXT NOT NULL,
                description TEXT NULL,
                status TEXT NOT NULL CHECK (status IN ('active', 'disabled')),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                disabled_at TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS queues_org_status
                ON queues (organization_id, status, name, queue_id);
            CREATE TABLE IF NOT EXISTS queue_members (
                organization_id TEXT NOT NULL,
                queue_id TEXT NOT NULL,
                user_id TEXT NOT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, queue_id, user_id)
            );
            CREATE TABLE IF NOT EXISTS work_items (
                work_item_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                operation_id TEXT NULL,
                queue_id TEXT NULL,
                kind TEXT NOT NULL,
                title TEXT NOT NULL,
                description TEXT NULL,
                status TEXT NOT NULL CHECK (status IN (
                    'open', 'assigned', 'in_progress', 'blocked',
                    'waiting_for_decision', 'done', 'cancelled')),
                priority TEXT NOT NULL,
                assignee_type TEXT NULL CHECK (
                    assignee_type IS NULL OR assignee_type IN ('person', 'team', 'queue')),
                assignee_id TEXT NULL,
                due_at TEXT NULL,
                completion_criteria_json TEXT NOT NULL,
                blocked_reason_code TEXT NULL,
                cancellation_reason_code TEXT NULL,
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                completed_at TEXT NULL,
                cancelled_at TEXT NULL,
                CHECK ((assignee_type IS NULL AND assignee_id IS NULL)
                    OR (assignee_type IS NOT NULL AND assignee_id IS NOT NULL))
            );
            CREATE INDEX IF NOT EXISTS work_items_org_updated
                ON work_items (organization_id, updated_at DESC, work_item_id);
            CREATE INDEX IF NOT EXISTS work_items_org_queue
                ON work_items (organization_id, queue_id, status, updated_at DESC);
            CREATE INDEX IF NOT EXISTS work_items_org_assignee
                ON work_items (organization_id, assignee_type, assignee_id, status);
            CREATE INDEX IF NOT EXISTS work_items_org_operation
                ON work_items (organization_id, operation_id, status);
            CREATE INDEX IF NOT EXISTS work_items_org_status
                ON work_items (organization_id, status, due_at);
            CREATE TABLE IF NOT EXISTS work_item_dependencies (
                organization_id TEXT NOT NULL,
                work_item_id TEXT NOT NULL,
                depends_on_work_item_id TEXT NOT NULL,
                created_by_user_id TEXT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, work_item_id, depends_on_work_item_id),
                CHECK (work_item_id <> depends_on_work_item_id)
            );
            CREATE INDEX IF NOT EXISTS work_item_dependencies_org_target
                ON work_item_dependencies (organization_id, depends_on_work_item_id);
            CREATE TABLE IF NOT EXISTS work_item_events (
                sequence INTEGER PRIMARY KEY AUTOINCREMENT,
                event_id TEXT NOT NULL UNIQUE,
                organization_id TEXT NOT NULL,
                work_item_id TEXT NOT NULL,
                operation_id TEXT NULL,
                event_type TEXT NOT NULL,
                actor_type TEXT NOT NULL,
                actor_id TEXT NULL,
                summary_code TEXT NOT NULL,
                metadata_json TEXT NOT NULL,
                occurred_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS work_item_events_org_item
                ON work_item_events (organization_id, work_item_id, sequence);
            CREATE TABLE IF NOT EXISTS work_item_decisions (
                decision_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                work_item_id TEXT NOT NULL,
                operation_id TEXT NULL,
                prompt TEXT NOT NULL,
                due_at TEXT NULL,
                status TEXT NOT NULL CHECK (status IN ('open', 'recorded')),
                outcome TEXT NULL CHECK (
                    outcome IS NULL OR outcome IN ('approved', 'rejected', 'change_requested')),
                note TEXT NULL,
                decider_user_id TEXT NULL,
                created_by_user_id TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                decided_at TEXT NULL,
                CHECK ((status = 'open' AND outcome IS NULL)
                    OR (status = 'recorded' AND outcome IS NOT NULL))
            );
            CREATE INDEX IF NOT EXISTS work_item_decisions_org_item
                ON work_item_decisions (organization_id, work_item_id, created_at, decision_id);
            CREATE UNIQUE INDEX IF NOT EXISTS work_item_decisions_one_open
                ON work_item_decisions (organization_id, work_item_id)
                WHERE status = 'open';
            CREATE TRIGGER IF NOT EXISTS work_item_decisions_recorded_immutable
            BEFORE UPDATE ON work_item_decisions
            WHEN OLD.status = 'recorded'
            BEGIN
                SELECT RAISE(ABORT, 'recorded decision is immutable');
            END;
            """),
        new(
            4,
            "operations_views_and_timeline_indexes",
            """
            CREATE INDEX IF NOT EXISTS operation_timeline_org_sequence
                ON operation_timeline (organization_id, sequence DESC);
            CREATE INDEX IF NOT EXISTS operation_timeline_org_operation_sequence
                ON operation_timeline (organization_id, operation_id, sequence);
            CREATE INDEX IF NOT EXISTS work_items_org_due
                ON work_items (organization_id, due_at, status);
            CREATE INDEX IF NOT EXISTS work_item_decisions_org_status_due
                ON work_item_decisions (organization_id, status, due_at);
            CREATE INDEX IF NOT EXISTS commitments_org_due
                ON commitments (organization_id, due_at, state);
            """),
        new(
            5,
            "operations_resource_links_and_versions",
            """
            CREATE TABLE operation_links_next (
                organization_id TEXT NOT NULL,
                link_id TEXT NOT NULL,
                operation_id TEXT NULL,
                source_type TEXT NOT NULL,
                source_id TEXT NOT NULL,
                target_type TEXT NOT NULL,
                target_id TEXT NOT NULL,
                target_version INTEGER NULL,
                relation TEXT NOT NULL,
                created_by_user_id TEXT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, link_id)
            );
            INSERT INTO operation_links_next (
                organization_id, link_id, operation_id, source_type, source_id,
                target_type, target_id, target_version, relation,
                created_by_user_id, created_at)
            SELECT organization_id, link_id, operation_id, source_type, source_id,
                   target_type, target_id, NULL, relation,
                   created_by_user_id, created_at
            FROM operation_links;
            DROP TABLE operation_links;
            ALTER TABLE operation_links_next RENAME TO operation_links;
            CREATE INDEX IF NOT EXISTS operation_links_org_operation
                ON operation_links (organization_id, operation_id, created_at, link_id);
            CREATE INDEX IF NOT EXISTS operation_links_org_source
                ON operation_links (
                    organization_id, source_type, source_id, created_at, link_id);
            CREATE UNIQUE INDEX IF NOT EXISTS operation_links_unique_target
                ON operation_links (
                    organization_id, source_type, source_id,
                    target_type, target_id, relation,
                    COALESCE(target_version, 0));
            """),
        new(
            6,
            "operations_run_outbox_and_observations",
            """
            CREATE TABLE IF NOT EXISTS operations_outbox (
                organization_id TEXT NOT NULL,
                outbox_id TEXT NOT NULL,
                source_type TEXT NOT NULL CHECK (source_type IN ('work_item', 'operation')),
                source_id TEXT NOT NULL,
                operation_id TEXT NULL,
                work_item_id TEXT NULL,
                project_id TEXT NOT NULL,
                workflow_id TEXT NOT NULL,
                workflow_version TEXT NOT NULL,
                inputs_json TEXT NOT NULL,
                provider TEXT NULL,
                model TEXT NULL,
                connections_json TEXT NULL,
                request_key TEXT NOT NULL,
                actor_type TEXT NOT NULL,
                actor_id TEXT NULL,
                actor_name TEXT NOT NULL,
                actor_user_id TEXT NULL,
                actor_service_identity_id TEXT NULL,
                actor_agent_id TEXT NULL,
                actor_scopes_json TEXT NOT NULL,
                status TEXT NOT NULL CHECK (status IN (
                    'pending', 'dispatching', 'dispatched', 'failed')),
                attempts INTEGER NOT NULL DEFAULT 0 CHECK (attempts >= 0),
                lease_owner TEXT NULL,
                lease_expires_at TEXT NULL,
                next_attempt_at TEXT NOT NULL,
                last_error TEXT NULL,
                run_id TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                dispatched_at TEXT NULL,
                PRIMARY KEY (organization_id, outbox_id),
                UNIQUE (organization_id, request_key)
            );
            CREATE INDEX IF NOT EXISTS operations_outbox_due
                ON operations_outbox (status, next_attempt_at, created_at);
            CREATE INDEX IF NOT EXISTS operations_outbox_source
                ON operations_outbox (
                    organization_id, source_type, source_id, created_at, outbox_id);
            CREATE INDEX IF NOT EXISTS operations_outbox_operation
                ON operations_outbox (
                    organization_id, operation_id, created_at, outbox_id);
            CREATE INDEX IF NOT EXISTS operations_outbox_run
                ON operations_outbox (organization_id, run_id);

            CREATE TABLE IF NOT EXISTS operation_run_inbox (
                organization_id TEXT NOT NULL,
                run_id TEXT NOT NULL,
                run_sequence INTEGER NOT NULL CHECK (run_sequence > 0),
                inbox_id TEXT NOT NULL UNIQUE,
                project_id TEXT NULL,
                event_type TEXT NOT NULL,
                status TEXT NULL,
                waiting_step_id TEXT NULL,
                occurred_at TEXT NOT NULL,
                observed_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, run_id, run_sequence)
            );
            CREATE INDEX IF NOT EXISTS operation_run_inbox_run
                ON operation_run_inbox (organization_id, run_id, run_sequence);

            CREATE TABLE IF NOT EXISTS operation_run_states (
                organization_id TEXT NOT NULL,
                run_id TEXT NOT NULL,
                project_id TEXT NULL,
                status TEXT NULL,
                waiting_step_id TEXT NULL,
                last_sequence INTEGER NOT NULL DEFAULT 0 CHECK (last_sequence >= 0),
                observed_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, run_id)
            );
            CREATE INDEX IF NOT EXISTS operation_run_states_org_status
                ON operation_run_states (organization_id, status, observed_at);
            """),
        new(
            7,
            "operations_business_events",
            """
            CREATE TABLE IF NOT EXISTS business_events (
                sequence INTEGER PRIMARY KEY AUTOINCREMENT,
                event_id TEXT NOT NULL UNIQUE,
                organization_id TEXT NOT NULL,
                event_type TEXT NOT NULL,
                subject_type TEXT NOT NULL,
                subject_id TEXT NOT NULL,
                source TEXT NOT NULL CHECK (
                    source IN ('internal', 'run', 'integration', 'user', 'system')),
                correlation_id TEXT NULL,
                event_key TEXT NOT NULL,
                payload_json TEXT NOT NULL,
                occurred_at TEXT NOT NULL,
                created_at TEXT NOT NULL,
                UNIQUE (organization_id, event_key)
            );
            CREATE INDEX IF NOT EXISTS business_events_org_sequence
                ON business_events (organization_id, sequence);
            CREATE INDEX IF NOT EXISTS business_events_org_type_sequence
                ON business_events (organization_id, event_type, sequence);
            CREATE INDEX IF NOT EXISTS business_events_org_subject_sequence
                ON business_events (
                    organization_id, subject_type, subject_id, sequence);
            CREATE INDEX IF NOT EXISTS business_events_org_source_sequence
                ON business_events (organization_id, source, sequence);
            CREATE INDEX IF NOT EXISTS business_events_org_occurred
                ON business_events (organization_id, occurred_at, sequence);
            CREATE TRIGGER IF NOT EXISTS business_events_immutable
            BEFORE UPDATE ON business_events
            BEGIN
                SELECT RAISE(ABORT, 'business event is immutable');
            END;

            CREATE TABLE IF NOT EXISTS business_event_maintenance (
                singleton INTEGER PRIMARY KEY CHECK (singleton = 1)
            );
            CREATE TRIGGER IF NOT EXISTS business_events_append_only
            BEFORE DELETE ON business_events
            WHEN NOT EXISTS (
                SELECT 1 FROM business_event_maintenance WHERE singleton = 1)
            BEGIN
                SELECT RAISE(ABORT, 'business event log is append-only');
            END;

            CREATE TABLE IF NOT EXISTS business_event_duplicates (
                organization_id TEXT NOT NULL,
                event_key TEXT NOT NULL,
                event_type TEXT NOT NULL,
                duplicate_count INTEGER NOT NULL DEFAULT 0,
                first_duplicate_at TEXT NOT NULL,
                last_duplicate_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, event_key)
            );
            """),
        new(
            8,
            "operations_rules_and_triggers",
            """
            CREATE TABLE IF NOT EXISTS rules (
                rule_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                owner_user_id TEXT NULL,
                name TEXT NOT NULL,
                description TEXT NULL,
                status TEXT NOT NULL CHECK (status IN ('enabled', 'disabled')),
                current_version INTEGER NOT NULL CHECK (current_version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS rules_org_updated
                ON rules (organization_id, updated_at DESC, rule_id);

            CREATE TABLE IF NOT EXISTS rule_versions (
                organization_id TEXT NOT NULL,
                rule_id TEXT NOT NULL,
                version INTEGER NOT NULL CHECK (version > 0),
                name TEXT NOT NULL,
                description TEXT NULL,
                trigger_json TEXT NOT NULL,
                conditions_json TEXT NOT NULL,
                actions_json TEXT NOT NULL,
                automation_identity_id TEXT NOT NULL,
                catalogue_version TEXT NOT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, rule_id, version)
            );
            CREATE TRIGGER IF NOT EXISTS rule_versions_immutable
            BEFORE UPDATE ON rule_versions
            BEGIN
                SELECT RAISE(ABORT, 'rule version is immutable');
            END;
            CREATE TRIGGER IF NOT EXISTS rule_versions_append_only
            BEFORE DELETE ON rule_versions
            WHEN NOT EXISTS (
                SELECT 1 FROM business_event_maintenance WHERE singleton = 1)
            BEGIN
                SELECT RAISE(ABORT, 'rule version is immutable');
            END;

            CREATE TABLE IF NOT EXISTS triggers (
                trigger_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                rule_id TEXT NOT NULL,
                rule_version INTEGER NOT NULL CHECK (rule_version > 0),
                kind TEXT NOT NULL CHECK (kind IN ('event', 'time')),
                enabled INTEGER NOT NULL DEFAULT 0 CHECK (enabled IN (0, 1)),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                UNIQUE (organization_id, rule_id, rule_version)
            );
            CREATE INDEX IF NOT EXISTS triggers_org_rule
                ON triggers (organization_id, rule_id, rule_version);
            CREATE INDEX IF NOT EXISTS triggers_org_enabled
                ON triggers (organization_id, enabled, trigger_id);
            """),
        new(
            9,
            "operations_automation_identity_and_rule_runs",
            """
            CREATE TABLE IF NOT EXISTS automation_identity_designations (
                organization_id TEXT PRIMARY KEY,
                service_identity_id TEXT NOT NULL,
                designated_by_user_id TEXT NULL,
                designated_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS rule_event_cursors (
                organization_id TEXT PRIMARY KEY,
                last_sequence INTEGER NOT NULL DEFAULT 0,
                updated_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS rule_runs (
                rule_run_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                rule_id TEXT NOT NULL,
                rule_version INTEGER NOT NULL CHECK (rule_version > 0),
                trigger_id TEXT NULL,
                event_id TEXT NULL,
                event_sequence INTEGER NULL,
                trigger_or_event_key TEXT NOT NULL,
                state_read_at TEXT NOT NULL,
                status TEXT NOT NULL CHECK (
                    status IN ('pending', 'running', 'succeeded', 'not_matched', 'failed')),
                outcome TEXT NULL,
                action_results_json TEXT NOT NULL DEFAULT '[]',
                attempt_count INTEGER NOT NULL DEFAULT 0,
                failure_code TEXT NULL,
                automation_identity_id TEXT NOT NULL,
                claim_owner TEXT NULL,
                lease_token TEXT NULL,
                lease_expires_at TEXT NULL,
                exception_work_item_id TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                UNIQUE (organization_id, rule_id, rule_version, trigger_or_event_key)
            );
            CREATE INDEX IF NOT EXISTS rule_runs_org_created
                ON rule_runs (organization_id, created_at DESC, rule_run_id);
            CREATE INDEX IF NOT EXISTS rule_runs_status_lease
                ON rule_runs (status, lease_expires_at);

            CREATE TABLE IF NOT EXISTS rule_run_actions (
                rule_run_action_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                rule_run_id TEXT NOT NULL,
                action_index INTEGER NOT NULL CHECK (action_index >= 0),
                action_kind TEXT NOT NULL,
                status TEXT NOT NULL CHECK (
                    status IN ('succeeded', 'denied', 'failed')),
                target_type TEXT NULL,
                target_id TEXT NULL,
                result_code TEXT NULL,
                result_json TEXT NOT NULL DEFAULT '{}',
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                UNIQUE (rule_run_id, action_index)
            );
            CREATE INDEX IF NOT EXISTS rule_run_actions_run
                ON rule_run_actions (organization_id, rule_run_id, action_index);
            """),
        new(
            10,
            "operations_time_triggers",
            """
            ALTER TABLE triggers ADD COLUMN next_due_at TEXT NULL;
            ALTER TABLE triggers ADD COLUMN last_fired_at TEXT NULL;
            ALTER TABLE triggers ADD COLUMN status TEXT NOT NULL DEFAULT 'scheduled'
                CHECK (status IN (
                    'scheduled', 'due', 'running', 'succeeded', 'failed',
                    'disabled', 'cancelled'));
            ALTER TABLE triggers ADD COLUMN catch_up_policy TEXT NOT NULL DEFAULT 'latest'
                CHECK (catch_up_policy IN ('latest', 'skip', 'all'));
            ALTER TABLE triggers ADD COLUMN catch_up_limit INTEGER NOT NULL DEFAULT 5
                CHECK (catch_up_limit BETWEEN 1 AND 100);
            ALTER TABLE triggers ADD COLUMN retry_max_attempts INTEGER NOT NULL DEFAULT 3
                CHECK (retry_max_attempts BETWEEN 1 AND 10);
            ALTER TABLE triggers ADD COLUMN retry_base_seconds INTEGER NOT NULL DEFAULT 5
                CHECK (retry_base_seconds BETWEEN 1 AND 300);
            ALTER TABLE triggers ADD COLUMN claimed_by TEXT NULL;
            ALTER TABLE triggers ADD COLUMN claimed_at TEXT NULL;
            ALTER TABLE triggers ADD COLUMN claimed_scheduled_for TEXT NULL;
            ALTER TABLE triggers ADD COLUMN lease_token TEXT NULL;
            ALTER TABLE triggers ADD COLUMN lease_expires_at TEXT NULL;
            ALTER TABLE triggers ADD COLUMN attempt_count INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE triggers ADD COLUMN failure_code TEXT NULL;
            ALTER TABLE triggers ADD COLUMN last_outcome TEXT NULL;
            ALTER TABLE triggers ADD COLUMN scheduled_reference_at TEXT NULL;
            ALTER TABLE triggers ADD COLUMN last_skipped_count INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE triggers ADD COLUMN last_skipped_first_for TEXT NULL;
            ALTER TABLE triggers ADD COLUMN last_skipped_last_for TEXT NULL;
            ALTER TABLE triggers ADD COLUMN catch_up_remaining INTEGER NOT NULL DEFAULT 0;

            UPDATE triggers SET status = 'disabled' WHERE enabled = 0;

            CREATE INDEX IF NOT EXISTS triggers_due
                ON triggers (kind, enabled, next_due_at, organization_id);
            CREATE INDEX IF NOT EXISTS triggers_lease
                ON triggers (kind, status, lease_expires_at);

            CREATE TABLE IF NOT EXISTS trigger_fires (
                trigger_fire_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                trigger_id TEXT NOT NULL,
                scheduled_for TEXT NOT NULL,
                status TEXT NOT NULL CHECK (
                    status IN ('claimed', 'succeeded', 'not_matched', 'failed', 'skipped')),
                rule_run_id TEXT NULL,
                lease_token TEXT NULL,
                failure_code TEXT NULL,
                outcome TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                UNIQUE (trigger_id, scheduled_for)
            );
            CREATE INDEX IF NOT EXISTS trigger_fires_org
                ON trigger_fires (organization_id, trigger_id, scheduled_for);
            """),
        new(
            11,
            "operations_calendars_and_risk",
            """
            CREATE TABLE IF NOT EXISTS organization_time_zones (
                organization_id TEXT PRIMARY KEY,
                time_zone TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                updated_by_user_id TEXT NULL
            );
            CREATE TABLE IF NOT EXISTS calendars (
                calendar_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                name TEXT NOT NULL,
                description TEXT NULL,
                time_zone TEXT NOT NULL,
                weekly_windows_json TEXT NOT NULL,
                date_overrides_json TEXT NOT NULL DEFAULT '[]',
                dated_exceptions_json TEXT NOT NULL DEFAULT '[]',
                closures_json TEXT NOT NULL DEFAULT '[]',
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS calendars_org_name
                ON calendars (organization_id, name COLLATE NOCASE, calendar_id);
            CREATE TABLE IF NOT EXISTS commitment_risk_policies (
                organization_id TEXT NOT NULL,
                operation_type_key TEXT NOT NULL,
                at_risk_lead_seconds INTEGER NOT NULL CHECK (at_risk_lead_seconds BETWEEN 0 AND 2592000),
                require_incomplete_work INTEGER NOT NULL CHECK (require_incomplete_work IN (0, 1)),
                updated_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, operation_type_key)
            );
            ALTER TABLE commitments ADD COLUMN calendar_id TEXT NULL;
            ALTER TABLE commitments ADD COLUMN deadline_kind TEXT NOT NULL DEFAULT 'fixed'
                CHECK (deadline_kind IN ('fixed', 'business_days', 'business_hours'));
            ALTER TABLE commitments ADD COLUMN deadline_amount INTEGER NULL
                CHECK (deadline_amount IS NULL OR deadline_amount > 0);
            ALTER TABLE commitments ADD COLUMN deadline_anchor_at TEXT NULL;
            CREATE INDEX IF NOT EXISTS commitments_org_calendar
                ON commitments (organization_id, calendar_id);
            CREATE TABLE IF NOT EXISTS commitment_breaches (
                commitment_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                operation_id TEXT NOT NULL,
                due_at TEXT NOT NULL,
                breached_at TEXT NOT NULL,
                reason_code TEXT NOT NULL,
                condition_key TEXT NOT NULL,
                created_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS commitment_breaches_org
                ON commitment_breaches (organization_id, breached_at, commitment_id);
            """),
        new(
            12,
            "operations_resources_and_reservations",
            """
            CREATE TABLE IF NOT EXISTS resource_types (
                resource_type_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                type_key TEXT NOT NULL,
                name TEXT NOT NULL,
                description TEXT NULL,
                capacity_shape TEXT NOT NULL CHECK (
                    capacity_shape IN ('calendar_time', 'quantity', 'external_slot')),
                max_capacity INTEGER NOT NULL CHECK (max_capacity BETWEEN 1 AND 1000000),
                default_capacity INTEGER NOT NULL CHECK (
                    default_capacity BETWEEN 1 AND max_capacity),
                allow_same_operation_overlap INTEGER NOT NULL CHECK (
                    allow_same_operation_overlap IN (0, 1)),
                default_setup_buffer_seconds INTEGER NOT NULL CHECK (
                    default_setup_buffer_seconds BETWEEN 0 AND 86400),
                default_teardown_buffer_seconds INTEGER NOT NULL CHECK (
                    default_teardown_buffer_seconds BETWEEN 0 AND 86400),
                default_min_gap_seconds INTEGER NOT NULL CHECK (
                    default_min_gap_seconds BETWEEN 0 AND 604800),
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                UNIQUE (organization_id, type_key)
            );
            CREATE INDEX IF NOT EXISTS resource_types_org_name
                ON resource_types (organization_id, name COLLATE NOCASE, resource_type_id);

            CREATE TABLE IF NOT EXISTS resources (
                resource_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                resource_type_id TEXT NOT NULL,
                name TEXT NOT NULL,
                description TEXT NULL,
                status TEXT NOT NULL CHECK (status IN ('active', 'disabled')),
                time_zone TEXT NOT NULL,
                calendar_id TEXT NULL,
                reference_type TEXT NULL,
                reference_id TEXT NULL,
                capacity INTEGER NOT NULL CHECK (capacity BETWEEN 0 AND 1000000),
                location TEXT NULL,
                weekly_windows_json TEXT NOT NULL,
                exceptions_json TEXT NOT NULL,
                setup_buffer_seconds INTEGER NOT NULL CHECK (
                    setup_buffer_seconds BETWEEN 0 AND 86400),
                teardown_buffer_seconds INTEGER NOT NULL CHECK (
                    teardown_buffer_seconds BETWEEN 0 AND 86400),
                min_gap_seconds INTEGER NOT NULL CHECK (
                    min_gap_seconds BETWEEN 0 AND 604800),
                allow_same_operation_overlap INTEGER NOT NULL CHECK (
                    allow_same_operation_overlap IN (0, 1)),
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS resources_org_name
                ON resources (organization_id, name COLLATE NOCASE, resource_id);
            CREATE INDEX IF NOT EXISTS resources_org_type
                ON resources (organization_id, resource_type_id, resource_id);
            CREATE INDEX IF NOT EXISTS resources_org_calendar
                ON resources (organization_id, calendar_id);
            CREATE INDEX IF NOT EXISTS resources_org_status
                ON resources (organization_id, status, resource_id);

            CREATE TABLE IF NOT EXISTS reservation_sets (
                reservation_set_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                status TEXT NOT NULL CHECK (
                    status IN ('held', 'confirmed', 'cancelled', 'fulfilled', 'no_show', 'expired')),
                version INTEGER NOT NULL CHECK (version > 0),
                operation_id TEXT NULL,
                commitment_id TEXT NULL,
                work_item_id TEXT NULL,
                hold_expires_at TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                cancelled_at TEXT NULL,
                fulfilled_at TEXT NULL,
                no_show_at TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS reservation_sets_org_updated
                ON reservation_sets (organization_id, updated_at DESC, reservation_set_id);
            CREATE INDEX IF NOT EXISTS reservation_sets_org_status
                ON reservation_sets (organization_id, status, updated_at DESC);
            CREATE INDEX IF NOT EXISTS reservation_sets_org_operation
                ON reservation_sets (organization_id, operation_id);
            CREATE INDEX IF NOT EXISTS reservation_sets_org_commitment
                ON reservation_sets (organization_id, commitment_id);
            CREATE INDEX IF NOT EXISTS reservation_sets_org_work_item
                ON reservation_sets (organization_id, work_item_id);
            CREATE INDEX IF NOT EXISTS reservation_sets_org_hold_expiry
                ON reservation_sets (organization_id, status, hold_expires_at);

            CREATE TABLE IF NOT EXISTS reservations (
                reservation_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                reservation_set_id TEXT NOT NULL,
                resource_id TEXT NOT NULL,
                resource_type_id TEXT NOT NULL,
                operation_id TEXT NULL,
                commitment_id TEXT NULL,
                work_item_id TEXT NULL,
                quantity INTEGER NOT NULL CHECK (quantity > 0),
                start_at TEXT NOT NULL,
                end_at TEXT NOT NULL,
                blocked_start_at TEXT NOT NULL,
                blocked_end_at TEXT NOT NULL,
                status TEXT NOT NULL CHECK (
                    status IN ('held', 'confirmed', 'cancelled', 'fulfilled', 'no_show', 'expired')),
                version INTEGER NOT NULL CHECK (version > 0),
                hold_expires_at TEXT NULL,
                setup_buffer_seconds INTEGER NOT NULL CHECK (
                    setup_buffer_seconds BETWEEN 0 AND 86400),
                teardown_buffer_seconds INTEGER NOT NULL CHECK (
                    teardown_buffer_seconds BETWEEN 0 AND 86400),
                min_gap_seconds INTEGER NOT NULL CHECK (
                    min_gap_seconds BETWEEN 0 AND 604800),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                UNIQUE (organization_id, reservation_set_id, resource_id)
            );
            CREATE INDEX IF NOT EXISTS reservations_org_resource_status_interval
                ON reservations (organization_id, resource_id, status, start_at, end_at);
            CREATE INDEX IF NOT EXISTS reservations_org_resource_blocked
                ON reservations (organization_id, resource_id, status, blocked_start_at, blocked_end_at);
            CREATE INDEX IF NOT EXISTS reservations_org_set
                ON reservations (organization_id, reservation_set_id, reservation_id);
            CREATE INDEX IF NOT EXISTS reservations_org_resource
                ON reservations (organization_id, resource_id, reservation_id);
            """),
        new(
            13,
            "operations_integrations",
            """
            CREATE TABLE IF NOT EXISTS integration_connections (
                organization_id TEXT NOT NULL,
                connection_id TEXT NOT NULL,
                name TEXT NOT NULL,
                adapter_kind TEXT NOT NULL,
                status TEXT NOT NULL CHECK (status IN ('active', 'disabled')),
                secret_reference TEXT NOT NULL,
                config_json TEXT NOT NULL,
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, connection_id),
                UNIQUE (organization_id, name)
            );
            CREATE INDEX IF NOT EXISTS integration_connections_org_status
                ON integration_connections (organization_id, status, connection_id);

            CREATE TABLE IF NOT EXISTS integration_connection_grants (
                organization_id TEXT NOT NULL,
                grant_id TEXT NOT NULL,
                connection_id TEXT NOT NULL,
                grantee_type TEXT NOT NULL CHECK (grantee_type IN ('endpoint', 'rule')),
                grantee_id TEXT NOT NULL,
                operations_json TEXT NOT NULL,
                status TEXT NOT NULL CHECK (status IN ('active', 'revoked')),
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, grant_id),
                UNIQUE (organization_id, connection_id, grantee_type, grantee_id)
            );
            CREATE INDEX IF NOT EXISTS integration_grants_org_connection
                ON integration_connection_grants (organization_id, connection_id, status);

            CREATE TABLE IF NOT EXISTS integration_inbound_endpoints (
                organization_id TEXT NOT NULL,
                endpoint_id TEXT NOT NULL,
                connection_id TEXT NOT NULL,
                name TEXT NOT NULL,
                mapping_type TEXT NOT NULL,
                mapping_config_json TEXT NOT NULL,
                status TEXT NOT NULL CHECK (status IN ('active', 'disabled')),
                max_body_bytes INTEGER NOT NULL CHECK (max_body_bytes BETWEEN 256 AND 1048576),
                rate_limit_per_minute INTEGER NOT NULL CHECK (rate_limit_per_minute BETWEEN 1 AND 600),
                replay_window_seconds INTEGER NOT NULL CHECK (replay_window_seconds BETWEEN 30 AND 86400),
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, endpoint_id),
                UNIQUE (organization_id, name)
            );
            CREATE INDEX IF NOT EXISTS integration_endpoints_org_connection
                ON integration_inbound_endpoints (organization_id, connection_id, status);

            CREATE TABLE IF NOT EXISTS integration_inbound_receipts (
                organization_id TEXT NOT NULL,
                receipt_id TEXT NOT NULL,
                endpoint_id TEXT NOT NULL,
                connection_id TEXT NOT NULL,
                provider_event_id TEXT NULL,
                status TEXT NOT NULL CHECK (status IN ('accepted', 'rejected', 'duplicate')),
                reason_code TEXT NULL,
                dedupe_key TEXT NULL,
                payload_hash TEXT NULL,
                payload_bytes INTEGER NOT NULL,
                received_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, receipt_id)
            );
            CREATE INDEX IF NOT EXISTS integration_receipts_org_endpoint_time
                ON integration_inbound_receipts (organization_id, endpoint_id, received_at);
            CREATE UNIQUE INDEX IF NOT EXISTS integration_receipts_dedupe
                ON integration_inbound_receipts (organization_id, endpoint_id, dedupe_key)
                WHERE dedupe_key IS NOT NULL;

            CREATE TABLE IF NOT EXISTS integration_action_outbox (
                organization_id TEXT NOT NULL,
                action_id TEXT NOT NULL,
                connection_id TEXT NOT NULL,
                operation TEXT NOT NULL CHECK (operation IN ('notification.deliver', 'webhook.post')),
                rule_id TEXT NULL,
                source_event_id TEXT NULL,
                source_type TEXT NOT NULL,
                source_id TEXT NOT NULL,
                target_json TEXT NOT NULL,
                request_json TEXT NOT NULL,
                idempotency_key TEXT NOT NULL,
                status TEXT NOT NULL CHECK (
                    status IN ('pending', 'dispatching', 'succeeded', 'failed', 'unknown')),
                attempts INTEGER NOT NULL DEFAULT 0,
                timeout_seconds INTEGER NOT NULL CHECK (timeout_seconds BETWEEN 1 AND 60),
                lease_owner TEXT NULL,
                lease_expires_at TEXT NULL,
                next_attempt_at TEXT NULL,
                last_error_code TEXT NULL,
                last_error TEXT NULL,
                external_id TEXT NULL,
                external_freshness_at TEXT NULL,
                response_json TEXT NULL,
                exception_work_item_id TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                completed_at TEXT NULL,
                PRIMARY KEY (organization_id, action_id),
                UNIQUE (organization_id, connection_id, idempotency_key)
            );
            CREATE INDEX IF NOT EXISTS integration_actions_org_status
                ON integration_action_outbox (organization_id, status, next_attempt_at, created_at);

            CREATE TABLE IF NOT EXISTS integration_action_exceptions (
                organization_id TEXT NOT NULL,
                exception_id TEXT NOT NULL,
                action_id TEXT NOT NULL,
                connection_id TEXT NOT NULL,
                work_item_id TEXT NOT NULL,
                status TEXT NOT NULL CHECK (status IN ('open', 'resolved')),
                reason_code TEXT NOT NULL,
                detail TEXT NOT NULL,
                resolution_note TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                resolved_at TEXT NULL,
                PRIMARY KEY (organization_id, exception_id),
                UNIQUE (organization_id, action_id)
            );
            CREATE INDEX IF NOT EXISTS integration_exceptions_org_status
                ON integration_action_exceptions (organization_id, status, created_at);
            """),
        new(
            14,
            "operations_saved_views",
            """
            CREATE TABLE IF NOT EXISTS operations_saved_views (
                organization_id TEXT NOT NULL,
                view_id TEXT NOT NULL,
                owner_user_id TEXT NOT NULL,
                name TEXT NOT NULL,
                view_type TEXT NOT NULL CHECK (
                    view_type IN ('today', 'overdue', 'work_items', 'queues',
                        'operations', 'commitments', 'resources', 'reservations', 'events')),
                filters_json TEXT NOT NULL,
                display_json TEXT NOT NULL,
                shared INTEGER NOT NULL CHECK (shared IN (0, 1)),
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, view_id)
            );
            CREATE INDEX IF NOT EXISTS operations_saved_views_org_type
                ON operations_saved_views (organization_id, view_type, shared, updated_at DESC);
            CREATE INDEX IF NOT EXISTS operations_saved_views_org_owner
                ON operations_saved_views (organization_id, owner_user_id, updated_at DESC);
            """),
    ];

    private readonly string _connectionString;
    private readonly object _gate = new();

    public OperationsStore(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        DatabasePath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Pooling = false,
        }.ToString();
        Initialize();
    }

    public string DatabasePath { get; }

    public int SchemaVersion => Migrations[^1].Version;

    /// <summary>
    /// Runs ordered, additive SQLite migrations. Each version is recorded once,
    /// so repeated startup is idempotent and leaves existing data intact.
    /// </summary>
    public void Initialize()
    {
        lock (_gate)
        {
            using var connection = Open();
            using (var pragma = connection.CreateCommand())
            {
                pragma.CommandText = "PRAGMA journal_mode = WAL;";
                pragma.ExecuteNonQuery();
            }

            using var transaction = connection.BeginTransaction(deferred: false);
            using (var create = connection.CreateCommand())
            {
                create.Transaction = transaction;
                create.CommandText = """
                    CREATE TABLE IF NOT EXISTS schema_migrations (
                        version INTEGER PRIMARY KEY,
                        name TEXT NOT NULL,
                        applied_at TEXT NOT NULL
                    );
                    """;
                create.ExecuteNonQuery();
            }

            var applied = AppliedVersions(connection, transaction);
            foreach (var migration in Migrations)
            {
                if (applied.Contains(migration.Version))
                {
                    continue;
                }

                using (var migrate = connection.CreateCommand())
                {
                    migrate.Transaction = transaction;
                    migrate.CommandText = migration.Sql;
                    migrate.ExecuteNonQuery();
                }

                using (var record = connection.CreateCommand())
                {
                    record.Transaction = transaction;
                    record.CommandText = """
                        INSERT INTO schema_migrations (version, name, applied_at)
                        VALUES ($version, $name, $applied);
                        """;
                    Add(record, "$version", migration.Version);
                    Add(record, "$name", migration.Name);
                    Add(record, "$applied", Timestamp(DateTimeOffset.UtcNow));
                    record.ExecuteNonQuery();
                }
            }

            transaction.Commit();
            RestrictFile(DatabasePath);
        }
    }

    public IReadOnlyList<OperationsMigrationRecord> AppliedMigrations()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT version, name, applied_at
                FROM schema_migrations
                ORDER BY version;
                """;
            using var reader = command.ExecuteReader();
            var rows = new List<OperationsMigrationRecord>();
            while (reader.Read())
            {
                rows.Add(new OperationsMigrationRecord(
                    reader.GetInt32(0),
                    reader.GetString(1),
                    DateTimeOffset.Parse(
                        reader.GetString(2),
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind)));
            }

            return rows;
        }
    }

    public bool TryGetIdempotency(
        string organizationId,
        string idempotencyKey,
        out OperationsIdempotencyRecord record)
    {
        RequireScope(organizationId, idempotencyKey);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT organization_id, idempotency_key, request_fingerprint,
                       response_status, response_content_type, response_location,
                       response_body, resource_id, created_at
                FROM operations_idempotency_keys
                WHERE organization_id = $organization AND idempotency_key = $key;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$key", idempotencyKey);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                record = null!;
                return false;
            }

            record = new OperationsIdempotencyRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt32(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                ParseTimestamp(reader.GetString(8)));
            return true;
        }
    }

    public void SaveIdempotency(OperationsIdempotencyRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        RequireScope(record.OrganizationId, record.IdempotencyKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(record.RequestFingerprint);
        ArgumentOutOfRangeException.ThrowIfLessThan(record.ResponseStatus, 100);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(record.ResponseStatus, 599);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO operations_idempotency_keys (
                    organization_id, idempotency_key, request_fingerprint,
                    response_status, response_content_type, response_location,
                    response_body, resource_id, created_at)
                VALUES (
                    $organization, $key, $fingerprint,
                    $status, $content_type, $location,
                    $body, $resource, $created)
                ON CONFLICT(organization_id, idempotency_key) DO UPDATE SET
                    request_fingerprint = excluded.request_fingerprint,
                    response_status = excluded.response_status,
                    response_content_type = excluded.response_content_type,
                    response_location = excluded.response_location,
                    response_body = excluded.response_body,
                    resource_id = excluded.resource_id,
                    created_at = excluded.created_at;
                """;
            Add(command, "$organization", record.OrganizationId);
            Add(command, "$key", record.IdempotencyKey);
            Add(command, "$fingerprint", record.RequestFingerprint);
            Add(command, "$status", record.ResponseStatus);
            Add(command, "$content_type", record.ResponseContentType);
            Add(command, "$location", record.ResponseLocation);
            Add(command, "$body", record.ResponseBody);
            Add(command, "$resource", record.ResourceId);
            Add(command, "$created", Timestamp(record.CreatedAt));
            command.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    public int PurgeIdempotencyBefore(string organizationId, DateTimeOffset cutoff)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM operations_idempotency_keys
                WHERE organization_id = $organization AND created_at < $cutoff;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$cutoff", Timestamp(cutoff));
            return command.ExecuteNonQuery();
        }
    }

    /// <summary>Prunes expired idempotency records for every organization.</summary>
    public int PurgeAllIdempotencyBefore(DateTimeOffset cutoff)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM operations_idempotency_keys
                WHERE created_at < $cutoff;
                """;
            Add(command, "$cutoff", Timestamp(cutoff));
            return command.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Removes every operations row owned by one organization. Used when an
    /// organization is removed, and by local owner reset for all organizations.
    /// </summary>
    public int PurgeOrganization(string organizationId)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var removed = 0;
            SetBusinessEventMaintenance(connection, transaction, true);
            foreach (var table in OrganizationTables)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText =
                    $"DELETE FROM {table} WHERE organization_id = $organization;";
                Add(command, "$organization", organizationId);
                removed += command.ExecuteNonQuery();
            }

            SetBusinessEventMaintenance(connection, transaction, false);
            transaction.Commit();
            return removed;
        }
    }

    /// <summary>Removes every operations row for all organizations (local owner reset).</summary>
    public int PurgeAllData()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var removed = 0;
            SetBusinessEventMaintenance(connection, transaction, true);
            foreach (var table in OrganizationTables)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = $"DELETE FROM {table};";
                removed += command.ExecuteNonQuery();
            }

            SetBusinessEventMaintenance(connection, transaction, false);
            transaction.Commit();
            return removed;
        }
    }

    private static readonly string[] OrganizationTables =
    [
        "operations_saved_views",
        "integration_action_exceptions",
        "integration_action_outbox",
        "integration_inbound_receipts",
        "integration_inbound_endpoints",
        "integration_connection_grants",
        "integration_connections",
        "reservations",
        "reservation_sets",
        "resources",
        "resource_types",
        "commitment_breaches",
        "commitment_risk_policies",
        "calendars",
        "organization_time_zones",
        "trigger_fires",
        "triggers",
        "rule_versions",
        "rules",
        "business_event_duplicates",
        "business_events",
        "operations_idempotency_keys",
        "operations_outbox",
        "operation_run_inbox",
        "operation_run_states",
        "operation_type_versions",
        "record_type_versions",
        "operation_links",
        "operation_timeline",
        "records",
        "record_relations",
        "record_index",
        "commitments",
        "operations",
        "parties",
        "work_item_decisions",
        "work_item_events",
        "work_item_dependencies",
        "work_items",
        "team_members",
        "teams",
        "queue_members",
        "queues",
    ];

    private static HashSet<int> AppliedVersions(
        SqliteConnection connection,
        SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT version FROM schema_migrations;";
        using var reader = command.ExecuteReader();
        var versions = new HashSet<int>();
        while (reader.Read())
        {
            versions.Add(reader.GetInt32(0));
        }

        return versions;
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout = 5000;";
        pragma.ExecuteNonQuery();
        return connection;
    }

    private static void RequireScope(string organizationId, string idempotencyKey)
    {
        RequireOrganization(organizationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        if (idempotencyKey.Length > 128
            || idempotencyKey.Any(character =>
                !(char.IsAsciiLetterOrDigit(character)
                    || character is '.' or '_' or '-' or ':')))
        {
            throw new ArgumentException(
                "idempotencyKey has an unsupported character.",
                nameof(idempotencyKey));
        }
    }

    private static void RequireOrganization(string organizationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
        if (organizationId.Length > 128)
        {
            throw new ArgumentException(
                "organizationId is too long.",
                nameof(organizationId));
        }
    }

    private static void Add(SqliteCommand command, string name, object? value) =>
        command.Parameters.AddWithValue(name, value ?? DBNull.Value);

    private static string Timestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static void RestrictFile(string path)
    {
        if (!OperatingSystem.IsWindows() && File.Exists(path))
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }
}
