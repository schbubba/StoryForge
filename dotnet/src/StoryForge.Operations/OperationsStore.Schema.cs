namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    private static Migration[] AdditionalMigrations() =>
    [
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
}
