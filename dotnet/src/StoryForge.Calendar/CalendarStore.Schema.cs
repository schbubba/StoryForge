namespace StoryForge.Calendar;

public sealed partial class CalendarStore
{
    private static Migration[] AdditionalMigrations() =>
    [
        new(
            2,
            "calendar_feeds_and_connections",
            """
            CREATE TABLE IF NOT EXISTS platform_feeds (
                feed_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                calendar_id TEXT NOT NULL,
                scope TEXT NOT NULL CHECK (scope IN ('personal', 'organization', 'project')),
                publisher_user_id TEXT NOT NULL,
                field_selection_json TEXT NOT NULL,
                token_selector TEXT NOT NULL,
                token_hash TEXT NOT NULL,
                token_version INTEGER NOT NULL CHECK (token_version > 0),
                status TEXT NOT NULL CHECK (status IN ('active', 'revoked')),
                created_at TEXT NOT NULL,
                rotated_at TEXT NULL,
                revoked_at TEXT NULL,
                updated_at TEXT NOT NULL,
                version INTEGER NOT NULL CHECK (version > 0),
                CHECK (
                    (status = 'revoked' AND revoked_at IS NOT NULL)
                    OR (status = 'active' AND revoked_at IS NULL)
                )
            );
            CREATE UNIQUE INDEX IF NOT EXISTS platform_feeds_token_selector
                ON platform_feeds (token_selector);
            CREATE INDEX IF NOT EXISTS platform_feeds_org_calendar_status
                ON platform_feeds (organization_id, calendar_id, status, feed_id);
            CREATE INDEX IF NOT EXISTS platform_feeds_revoked_retention
                ON platform_feeds (status, revoked_at, organization_id, feed_id);

            CREATE TABLE IF NOT EXISTS platform_connections (
                connection_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                owner_user_id TEXT NOT NULL,
                owner_type TEXT NOT NULL CHECK (owner_type IN ('user', 'organization')),
                provider TEXT NOT NULL CHECK (provider = 'google'),
                status TEXT NOT NULL CHECK (
                    status IN ('connected', 'needs_reauth', 'disabled', 'revoked')),
                secret_reference TEXT NULL CHECK (
                    secret_reference IS NULL OR secret_reference LIKE 'vault://%'),
                granted_scopes_json TEXT NOT NULL DEFAULT '[]',
                account_label TEXT NULL,
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                revoked_at TEXT NULL,
                CHECK (
                    (status IN ('connected', 'needs_reauth') AND secret_reference IS NOT NULL)
                    OR (status IN ('disabled', 'revoked') AND secret_reference IS NULL)
                ),
                CHECK (
                    (status = 'revoked' AND revoked_at IS NOT NULL)
                    OR (status <> 'revoked' AND revoked_at IS NULL)
                )
            );
            CREATE INDEX IF NOT EXISTS platform_connections_org_status
                ON platform_connections (organization_id, status, connection_id);

            CREATE TABLE IF NOT EXISTS platform_sync_bindings (
                binding_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                connection_id TEXT NOT NULL,
                calendar_id TEXT NOT NULL,
                direction TEXT NOT NULL CHECK (direction IN ('outbound', 'two_way')),
                status TEXT NOT NULL CHECK (status IN ('active', 'paused', 'disabled')),
                external_calendar_id TEXT NOT NULL,
                sync_token TEXT NULL,
                channel_metadata_json TEXT NULL,
                last_success_at TEXT NULL,
                last_error_code TEXT NULL,
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS platform_sync_bindings_connection_calendar
                ON platform_sync_bindings (connection_id, calendar_id);
            CREATE INDEX IF NOT EXISTS platform_sync_bindings_org_calendar
                ON platform_sync_bindings (organization_id, calendar_id, status, binding_id);
            CREATE INDEX IF NOT EXISTS platform_sync_bindings_org_connection
                ON platform_sync_bindings (organization_id, connection_id, status, binding_id);
            """),
        new(
            3,
            "calendar_sync_state",
            """
            CREATE TABLE IF NOT EXISTS platform_sync_mappings (
                mapping_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                binding_id TEXT NOT NULL,
                event_id TEXT NOT NULL,
                external_calendar_id TEXT NOT NULL,
                external_event_id TEXT NULL,
                ical_uid TEXT NOT NULL,
                external_etag TEXT NULL,
                external_updated_at TEXT NULL,
                last_synced_local_version INTEGER NOT NULL DEFAULT 0 CHECK (
                    last_synced_local_version >= 0),
                last_synced_hash TEXT NULL,
                local_tombstone_at TEXT NULL,
                external_tombstone_at TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS platform_sync_mappings_binding_event
                ON platform_sync_mappings (binding_id, event_id);
            CREATE INDEX IF NOT EXISTS platform_sync_mappings_org_event
                ON platform_sync_mappings (organization_id, event_id, binding_id);
            CREATE INDEX IF NOT EXISTS platform_sync_mappings_tombstones
                ON platform_sync_mappings (
                    local_tombstone_at, external_tombstone_at, organization_id, mapping_id);

            CREATE TABLE IF NOT EXISTS platform_sync_conflicts (
                conflict_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                connection_id TEXT NOT NULL,
                binding_id TEXT NOT NULL,
                event_id TEXT NOT NULL,
                fields_json TEXT NOT NULL,
                local_version INTEGER NOT NULL CHECK (local_version > 0),
                local_hash TEXT NOT NULL,
                external_etag TEXT NULL,
                external_hash TEXT NULL,
                state TEXT NOT NULL CHECK (
                    state IN ('open', 'resolved_local', 'resolved_external')),
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                resolved_at TEXT NULL,
                CHECK (
                    (state = 'open' AND resolved_at IS NULL)
                    OR (state IN ('resolved_local', 'resolved_external')
                        AND resolved_at IS NOT NULL)
                )
            );
            CREATE INDEX IF NOT EXISTS platform_sync_conflicts_org_state
                ON platform_sync_conflicts (organization_id, state, created_at, conflict_id);
            CREATE INDEX IF NOT EXISTS platform_sync_conflicts_retention
                ON platform_sync_conflicts (state, resolved_at, organization_id, conflict_id);

            CREATE TABLE IF NOT EXISTS platform_sync_outbox (
                outbox_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                connection_id TEXT NOT NULL,
                binding_id TEXT NOT NULL,
                event_id TEXT NOT NULL,
                event_version INTEGER NOT NULL CHECK (event_version > 0),
                operation TEXT NOT NULL CHECK (operation IN ('upsert', 'delete')),
                idempotency_key TEXT NOT NULL,
                status TEXT NOT NULL CHECK (
                    status IN ('pending', 'dispatching', 'succeeded', 'failed', 'unknown')),
                attempts INTEGER NOT NULL DEFAULT 0 CHECK (attempts >= 0),
                lease_owner TEXT NULL,
                lease_expires_at TEXT NULL,
                next_attempt_at TEXT NOT NULL,
                last_error_code TEXT NULL,
                external_event_id TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                completed_at TEXT NULL,
                UNIQUE (binding_id, idempotency_key),
                CHECK (
                    (status = 'dispatching'
                        AND lease_owner IS NOT NULL
                        AND lease_expires_at IS NOT NULL)
                    OR (status <> 'dispatching'
                        AND lease_owner IS NULL
                        AND lease_expires_at IS NULL)
                ),
                CHECK (
                    (status IN ('succeeded', 'failed') AND completed_at IS NOT NULL)
                    OR (status IN ('pending', 'dispatching', 'unknown') AND completed_at IS NULL)
                )
            );
            CREATE INDEX IF NOT EXISTS platform_sync_outbox_due
                ON platform_sync_outbox (status, next_attempt_at, created_at);
            CREATE INDEX IF NOT EXISTS platform_sync_outbox_binding_event
                ON platform_sync_outbox (
                    organization_id, binding_id, event_id, created_at, outbox_id);
            CREATE INDEX IF NOT EXISTS platform_sync_outbox_org_status
                ON platform_sync_outbox (organization_id, status, updated_at, outbox_id);
            """),
    ];
}
