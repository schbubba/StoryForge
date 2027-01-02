using Microsoft.Data.SqlClient;
using CronusFlow.Data;
using CronusFlow.Data.SqlServer;
using CronusFlow.Identity;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class Phase3SqlServerFoundationTests
{
    private const string Timestamp = "2026-01-01T00:00:00.0000000+00:00";
    private const string ContentHash =
        "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Phase3SqlServerTheory]
    [InlineData("platform")]
    [InlineData("workforce")]
    [InlineData("operations")]
    [InlineData("calendar")]
    [InlineData("email")]
    [InlineData("databases")]
    [InlineData("reporting")]
    [InlineData("webhooks")]
    public async Task Module_schema_initializes_validates_and_reports_current(string module)
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        var created = await InitializeModuleAsync(module, scope.OwnerOptions, CancellationToken.None);
        Assert.Equal(CronusFlowSchemaInitializationKind.Created, created.Kind);

        var validation = await ValidateModuleAsync(module, scope.OwnerOptions, CancellationToken.None);
        Assert.True(validation.Valid, validation.Reason);

        var current = await InitializeModuleAsync(module, scope.OwnerOptions, CancellationToken.None);
        Assert.Equal(CronusFlowSchemaInitializationKind.Current, current.Kind);
    }

    [Phase3SqlServerTheory]
    [InlineData("trigger")]
    [InlineData("policy")]
    [InlineData("check")]
    [InlineData("check_definition")]
    [InlineData("default")]
    [InlineData("column_type")]
    [InlineData("role_membership")]
    [InlineData("permission")]
    [InlineData("index")]
    public async Task Schema_validator_fails_closed_when_required_objects_change(string mutation)
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        await InitializeModuleAsync("workforce", scope.OwnerOptions, CancellationToken.None);
        await using var connection = await scope.OpenOwnerAsync();
        var sql = mutation switch
        {
            "trigger" => "DROP TRIGGER dbo.agent_lifecycle_events_no_delete;",
            "policy" => "DROP SECURITY POLICY dbo.TenantIsolationPolicy;",
            "check" => "ALTER TABLE dbo.human_members DROP CONSTRAINT ck_human_members_1;",
            "check_definition" => """
                ALTER TABLE dbo.human_members DROP CONSTRAINT ck_human_members_1;
                ALTER TABLE dbo.human_members ADD CONSTRAINT ck_human_members_1
                    CHECK ((LEN(member_id + N'x') - 1) BETWEEN 1 AND 200);
                """,
            "default" => """
                DECLARE @name sysname;
                SELECT @name = dc.name
                FROM sys.default_constraints AS dc
                JOIN sys.tables AS t ON t.object_id = dc.parent_object_id
                JOIN sys.columns AS c
                  ON c.object_id = t.object_id AND c.column_id = dc.parent_column_id
                WHERE t.name = N'job_definition_versions' AND c.name = N'row_version';
                EXEC(N'ALTER TABLE dbo.job_definition_versions DROP CONSTRAINT [' + @name + N'];');
                ALTER TABLE dbo.job_definition_versions ADD DEFAULT 2 FOR row_version;
                """,
            "column_type" => "ALTER TABLE dbo.workforce_bridge_runs ALTER COLUMN summary_json nvarchar(4000) NOT NULL;",
            "role_membership" => "ALTER ROLE db_datareader ADD MEMBER [storyforge_tenant_app];",
            "permission" => "REVOKE SELECT ON dbo.human_members FROM storyforge_tenant_app;",
            "index" => "DROP INDEX member_contact_points_primary ON dbo.member_contact_points;",
            _ => throw new InvalidOperationException("Unknown mutation."),
        };
        await ExecuteAsync(connection, sql);

        var validation = await ValidateModuleAsync("workforce", scope.OwnerOptions, CancellationToken.None);
        Assert.False(validation.Valid);
        Assert.False(string.IsNullOrWhiteSpace(validation.Reason));
    }

    [Phase3SqlServerFact]
    public async Task Platform_control_plane_has_seed_rows_and_role_boundary()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        await InitializeModuleAsync("platform", scope.OwnerOptions, CancellationToken.None);
        await using (var owner = await scope.OpenOwnerAsync())
        {
            Assert.Equal(2, await ScalarIntAsync(owner, "SELECT COUNT(*) FROM dbo.data_regions;"));
        }

        var platformLogin = await scope.CreateRoleLoginAsync(CronusFlowSqlServerSchemaObjects.PlatformRoleName);
        var tenantLogin = await scope.CreateRoleLoginAsync(CronusFlowSqlServerSchemaObjects.TenantRoleName);
        await using (var platform = new SqlConnection(scope.OptionsForLogin(platformLogin).CreateConnectionString()))
        {
            await platform.OpenAsync();
            Assert.Equal(2, await ScalarIntAsync(platform, "SELECT COUNT(*) FROM dbo.data_regions;"));
            await Assert.ThrowsAsync<SqlException>(() =>
                ScalarIntAsync(platform, "SELECT COUNT(*) FROM dbo.storyforge_schema;"));
            await Assert.ThrowsAsync<SqlException>(() =>
                ExecuteAsync(platform, "CREATE TABLE dbo._platform_escape (id int);"));
        }

        await using (var tenant = new SqlConnection(scope.OptionsForLogin(tenantLogin).CreateConnectionString()))
        {
            await tenant.OpenAsync();
            await Assert.ThrowsAsync<SqlException>(() =>
                ScalarIntAsync(tenant, "SELECT COUNT(*) FROM dbo.data_regions;"));
        }

        var tenantValidation = await CronusFlow.Platform.Data.SqlServer.PlatformSqlServerModuleDatabase
            .ValidateCurrentSchemaAsync(scope.OptionsForLogin(tenantLogin), CancellationToken.None);
        Assert.False(tenantValidation.Valid);
        Assert.Contains("owner/migration", tenantValidation.Reason, StringComparison.OrdinalIgnoreCase);

        var tenantInit = await Assert.ThrowsAsync<CronusFlowSchemaException>(() =>
            CronusFlow.Workforce.Data.SqlServer.WorkforceSqlServerModuleDatabase.InitializeAsync(
                scope.OptionsForLogin(tenantLogin),
                CancellationToken.None));
        Assert.Equal("schema_permission_denied", tenantInit.Code);
    }

    [Phase3SqlServerFact]
    public async Task Tenant_rls_enforces_context_and_blocks_missing_or_cross_tenant_access()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        await InitializeModuleAsync("operations", scope.OwnerOptions, CancellationToken.None);
        await using (var owner = await scope.OpenOwnerAsync())
        {
            await SeedDuplicateRowAsync(owner, "org_a", "key_a", "type");
            await SeedDuplicateRowAsync(owner, "org_b", "key_b", "type");
        }

        var tenantLogin = await scope.CreateRoleLoginAsync(CronusFlowSqlServerSchemaObjects.TenantRoleName);
        var platformLogin = await scope.CreateRoleLoginAsync(CronusFlowSqlServerSchemaObjects.PlatformRoleName);
        var tenantOptions = scope.OptionsForLogin(tenantLogin);
        await using var tenant = new SqlConnection(tenantOptions.CreateConnectionString());
        await tenant.OpenAsync();

        Assert.Equal(
            0,
            await ScalarIntAsync(tenant, "SELECT COUNT(*) FROM dbo.business_event_duplicates;"));
        await CronusFlowSqlServerTenantContext.SetAsync(
            tenant,
            CronusFlowSqlServerTenantScope.FromVerifiedJob("org_a", "job_1", "principal_a"));
        Assert.Equal(
            1,
            await ScalarIntAsync(tenant, "SELECT COUNT(*) FROM dbo.business_event_duplicates;"));
        await ExecuteAsync(
            tenant,
            """
            INSERT INTO dbo.business_event_duplicates
                (organization_id, event_key, event_type, duplicate_count, first_duplicate_at, last_duplicate_at)
            VALUES (N'org_a', N'key_c', N'type', 1, @timestamp, @timestamp);
            """,
            ("@timestamp", Timestamp));
        var crossInsert = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            tenant,
            """
            INSERT INTO dbo.business_event_duplicates
                (organization_id, event_key, event_type, duplicate_count, first_duplicate_at, last_duplicate_at)
            VALUES (N'org_b', N'key_cross', N'type', 1, @timestamp, @timestamp);
            """,
            ("@timestamp", Timestamp)));
        Assert.Contains("block predicate", crossInsert.Message, StringComparison.OrdinalIgnoreCase);
        var moveRow = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            tenant,
            "UPDATE dbo.business_event_duplicates SET organization_id = N'org_b' WHERE event_key = N'key_a';"));
        Assert.Contains("block predicate", moveRow.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            2,
            await ScalarIntAsync(
                tenant,
                "SELECT COUNT(*) FROM dbo.business_event_duplicates WHERE organization_id = N'org_a';"));

        await CronusFlowSqlServerTenantContext.ClearAsync(tenant);
        Assert.Equal(
            0,
            await ScalarIntAsync(tenant, "SELECT COUNT(*) FROM dbo.business_event_duplicates;"));

        await using (var platform = new SqlConnection(scope.OptionsForLogin(platformLogin).CreateConnectionString()))
        {
            await platform.OpenAsync();
            await Assert.ThrowsAsync<SqlException>(() =>
                ScalarIntAsync(platform, "SELECT COUNT(*) FROM dbo.business_event_duplicates;"));
        }
    }

    [Phase3SqlServerTheory]
    [InlineData("workforce")]
    [InlineData("calendar")]
    [InlineData("email")]
    [InlineData("databases")]
    [InlineData("reporting")]
    [InlineData("webhooks")]
    public async Task Module_rls_isolates_tenants(string module)
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        await InitializeModuleAsync(module, scope.OwnerOptions, CancellationToken.None);
        var (table, seedA, seedB) = module switch
        {
            "workforce" => (
                "workforce_bridge_runs",
                """
                INSERT INTO dbo.workforce_bridge_runs
                    (run_id, organization_id, mode, status, actor_principal_id, started_at, completed_at, summary_json)
                VALUES
                    (N'run_a1', N'org_a', N'preview', N'completed', N'principal_a', @timestamp, @timestamp, N'{}'),
                    (N'run_a2', N'org_a', N'preview', N'completed', N'principal_a', @timestamp, @timestamp, N'{}');
                """,
                """
                INSERT INTO dbo.workforce_bridge_runs
                    (run_id, organization_id, mode, status, actor_principal_id, started_at, completed_at, summary_json)
                VALUES
                    (N'run_b1', N'org_b', N'preview', N'completed', N'principal_b', @timestamp, @timestamp, N'{}');
                """),
            "calendar" => (
                "platform_calendars",
                """
                INSERT INTO dbo.platform_calendars
                    (calendar_id, organization_id, scope, owner_user_id, project_id, name, description,
                     time_zone, status, version, created_at, updated_at)
                VALUES
                    (N'cal_a1', N'org_a', N'organization', NULL, NULL, N'Calendar A1', NULL,
                     N'UTC', N'active', 1, @timestamp, @timestamp),
                    (N'cal_a2', N'org_a', N'organization', NULL, NULL, N'Calendar A2', NULL,
                     N'UTC', N'active', 1, @timestamp, @timestamp);
                """,
                """
                INSERT INTO dbo.platform_calendars
                    (calendar_id, organization_id, scope, owner_user_id, project_id, name, description,
                     time_zone, status, version, created_at, updated_at)
                VALUES
                    (N'cal_b1', N'org_b', N'organization', NULL, NULL, N'Calendar B1', NULL,
                     N'UTC', N'active', 1, @timestamp, @timestamp);
                """),
            "email" => (
                "email_connections",
                """
                INSERT INTO dbo.email_connections
                    (organization_id, connection_id, name, provider_kind, status, config_json,
                     secret_reference, granted_scopes_json, capabilities_json, account_label,
                     version, verified_at, last_verified_at, last_error_code, created_at, updated_at, revoked_at)
                VALUES
                    (N'org_a', N'conn_a1', N'Mailbox A1', N'local_smtp_imap', N'pending', N'{}',
                     N'vault://email/conn_a1', N'[]', N'[]', NULL, 1, NULL, NULL, NULL,
                     @timestamp, @timestamp, NULL),
                    (N'org_a', N'conn_a2', N'Mailbox A2', N'local_smtp_imap', N'pending', N'{}',
                     N'vault://email/conn_a2', N'[]', N'[]', NULL, 1, NULL, NULL, NULL,
                     @timestamp, @timestamp, NULL);
                """,
                """
                INSERT INTO dbo.email_connections
                    (organization_id, connection_id, name, provider_kind, status, config_json,
                     secret_reference, granted_scopes_json, capabilities_json, account_label,
                     version, verified_at, last_verified_at, last_error_code, created_at, updated_at, revoked_at)
                VALUES
                    (N'org_b', N'conn_b1', N'Mailbox B1', N'local_smtp_imap', N'pending', N'{}',
                     N'vault://email/conn_b1', N'[]', N'[]', NULL, 1, NULL, NULL, NULL,
                     @timestamp, @timestamp, NULL);
                """),
            "databases" => (
                "database_connections",
                """
                INSERT INTO dbo.database_connections
                    (organization_id, connection_id, name, engine, status, config_json, secret_reference,
                     version, verified_at, created_at, updated_at, deleted_at)
                VALUES
                    (N'org_a', N'conn_a1', N'warehouse A1', N'sqlite', N'active', N'{}', NULL,
                     1, NULL, @timestamp, @timestamp, NULL),
                    (N'org_a', N'conn_a2', N'warehouse A2', N'sqlite', N'active', N'{}', NULL,
                     1, NULL, @timestamp, @timestamp, NULL);
                """,
                """
                INSERT INTO dbo.database_connections
                    (organization_id, connection_id, name, engine, status, config_json, secret_reference,
                     version, verified_at, created_at, updated_at, deleted_at)
                VALUES
                    (N'org_b', N'conn_b1', N'warehouse B1', N'sqlite', N'active', N'{}', NULL,
                     1, NULL, @timestamp, @timestamp, NULL);
                """),
            "reporting" => (
                "report_definitions",
                """
                INSERT INTO dbo.report_definitions
                    (organization_id, report_key, created_at, updated_at, archived_at)
                VALUES
                    (N'org_a', N'rep_a1', @timestamp, @timestamp, NULL),
                    (N'org_a', N'rep_a2', @timestamp, @timestamp, NULL);
                """,
                """
                INSERT INTO dbo.report_definitions
                    (organization_id, report_key, created_at, updated_at, archived_at)
                VALUES (N'org_b', N'rep_b1', @timestamp, @timestamp, NULL);
                """),
            "webhooks" => (
                "webhook_subscriptions",
                """
                INSERT INTO dbo.webhook_subscriptions
                    (organization_id, subscription_id, name, project_id, target_url, event_types_json,
                     schema_version, secret_reference, status, version, secret_updated_at,
                     created_at, updated_at, deleted_at)
                VALUES
                    (N'org_a', N'sub_a1', N'Subscription A1', NULL, N'https://example.test/a1', N'["workflow.completed"]',
                     1, N'vault://webhooks/subscriptions/sub_a1', N'active', 1, NULL,
                     @timestamp, @timestamp, NULL),
                    (N'org_a', N'sub_a2', N'Subscription A2', NULL, N'https://example.test/a2', N'["workflow.completed"]',
                     1, N'vault://webhooks/subscriptions/sub_a2', N'active', 1, NULL,
                     @timestamp, @timestamp, NULL);
                """,
                """
                INSERT INTO dbo.webhook_subscriptions
                    (organization_id, subscription_id, name, project_id, target_url, event_types_json,
                     schema_version, secret_reference, status, version, secret_updated_at,
                     created_at, updated_at, deleted_at)
                VALUES
                    (N'org_b', N'sub_b1', N'Subscription B1', NULL, N'https://example.test/b1', N'["workflow.completed"]',
                     1, N'vault://webhooks/subscriptions/sub_b1', N'active', 1, NULL,
                     @timestamp, @timestamp, NULL);
                """),
            _ => throw new InvalidOperationException("Unknown module."),
        };
        await using (var owner = await scope.OpenOwnerAsync())
        {
            await SetOwnerContextAsync(owner, "org_a");
            await ExecuteAsync(owner, seedA, ("@timestamp", Timestamp));
            await SetOwnerContextAsync(owner, "org_b");
            await ExecuteAsync(owner, seedB, ("@timestamp", Timestamp));
        }

        var tenantLogin = await scope.CreateRoleLoginAsync(CronusFlowSqlServerSchemaObjects.TenantRoleName);
        await using var tenant = new SqlConnection(scope.OptionsForLogin(tenantLogin).CreateConnectionString());
        await tenant.OpenAsync();
        Assert.Equal(0, await ScalarIntAsync(tenant, $"SELECT COUNT(*) FROM dbo.{table};"));
        await CronusFlowSqlServerTenantContext.SetAsync(
            tenant,
            CronusFlowSqlServerTenantScope.FromVerifiedJob("org_a", "job_1", "principal_a"));
        Assert.Equal(2, await ScalarIntAsync(tenant, $"SELECT COUNT(*) FROM dbo.{table};"));
        await CronusFlowSqlServerTenantContext.SetAsync(
            tenant,
            CronusFlowSqlServerTenantScope.FromVerifiedJob("org_b", "job_1", "principal_b"));
        Assert.Equal(1, await ScalarIntAsync(tenant, $"SELECT COUNT(*) FROM dbo.{table};"));
    }

    [Phase3SqlServerFact]
    public async Task Workforce_and_operations_triggers_block_immutable_mutations()
    {
        await using var workforceScope = await Phase3SqlServerTestScope.CreateAsync();
        await InitializeModuleAsync("workforce", workforceScope.OwnerOptions, CancellationToken.None);
        await using (var connection = await workforceScope.OpenOwnerAsync())
        {
            await SetOwnerContextAsync(connection, "org_a");
            await ExecuteAsync(connection, "ALTER TABLE dbo.agent_lifecycle_events NOCHECK CONSTRAINT ALL;");
            await ExecuteAsync(
                connection,
                """
                INSERT INTO dbo.agent_lifecycle_events
                    (event_id, organization_id, agent_id, event_type, reason, actor_principal_id, occurred_at)
                VALUES (N'evt_1', N'org_a', N'agent_1', N'provisioned', NULL, N'principal_a', @timestamp);
                """,
                ("@timestamp", Timestamp));
            var updateError = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
                connection,
                "UPDATE dbo.agent_lifecycle_events SET reason = N'changed' WHERE event_id = N'evt_1';"));
            Assert.Contains("append-only", updateError.Message, StringComparison.OrdinalIgnoreCase);
            var deleteError = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
                connection,
                "DELETE FROM dbo.agent_lifecycle_events WHERE event_id = N'evt_1';"));
            Assert.Contains("append-only", deleteError.Message, StringComparison.OrdinalIgnoreCase);
        }

        await using var operationsScope = await Phase3SqlServerTestScope.CreateAsync();
        await InitializeModuleAsync("operations", operationsScope.OwnerOptions, CancellationToken.None);
        await using (var connection = await operationsScope.OpenOwnerAsync())
        {
            await SetOwnerContextAsync(connection, "org_a");
            await ExecuteAsync(
                connection,
                """
                INSERT INTO dbo.business_events
                    (event_id, organization_id, event_type, subject_type, subject_id, source,
                     correlation_id, event_key, payload_json, occurred_at, created_at)
                VALUES
                    (N'evt_1', N'org_a', N'test.event', N'work_item', N'item_1', N'internal',
                     NULL, N'key_1', N'{}', @timestamp, @timestamp);
                """,
                ("@timestamp", Timestamp));
            await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
                connection,
                "UPDATE dbo.business_events SET payload_json = N'{\"x\":1}' WHERE event_id = N'evt_1';"));
            await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
                connection,
                "DELETE FROM dbo.business_events WHERE event_id = N'evt_1';"));
            await ExecuteAsync(connection, "INSERT INTO dbo.business_event_maintenance (singleton) VALUES (1);");
            Assert.Equal(1, await ExecuteAsync(
                connection,
                "DELETE FROM dbo.business_events WHERE event_id = N'evt_1';"));

            await ExecuteAsync(
                connection,
                """
                INSERT INTO dbo.operation_type_versions
                    (organization_id, type_key, version, label, description, schema_json, state,
                     created_at, updated_at, published_at, disabled_at)
                VALUES
                    (N'org_a', N'case', 1, N'Case', NULL, N'{}', N'published',
                     @timestamp, @timestamp, @timestamp, NULL);
                """,
                ("@timestamp", Timestamp));
            var versionError = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
                connection,
                "UPDATE dbo.operation_type_versions SET label = N'Changed' WHERE organization_id = N'org_a' AND type_key = N'case' AND version = 1;"));
            Assert.Contains("immutable", versionError.Message, StringComparison.OrdinalIgnoreCase);

            await ExecuteAsync(
                connection,
                """
                INSERT INTO dbo.work_item_decisions
                    (decision_id, organization_id, work_item_id, operation_id, prompt, due_at,
                     status, outcome, note, decider_user_id, created_by_user_id,
                     created_at, updated_at, decided_at)
                VALUES
                    (N'decision_1', N'org_a', N'item_1', NULL, N'Approve?', NULL,
                     N'recorded', N'approved', NULL, NULL, N'principal_a',
                     @timestamp, @timestamp, NULL);
                """,
                ("@timestamp", Timestamp));
            var decisionError = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
                connection,
                "UPDATE dbo.work_item_decisions SET note = N'changed' WHERE decision_id = N'decision_1';"));
            Assert.Contains("immutable", decisionError.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Phase3SqlServerFact]
    public async Task Databases_triggers_and_case_insensitive_unique_indexes_are_enforced()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        await InitializeModuleAsync("databases", scope.OwnerOptions, CancellationToken.None);
        await using var connection = await scope.OpenOwnerAsync();
        await SetOwnerContextAsync(connection, "org_a");
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.database_connections
                (organization_id, connection_id, name, engine, status, config_json, secret_reference,
                 version, verified_at, created_at, updated_at, deleted_at)
            VALUES
                (N'org_a', N'conn_1', N'Warehouse', N'sqlite', N'active', N'{}', NULL,
                 1, NULL, @timestamp, @timestamp, NULL),
                (N'org_a', N'conn_2', N'analytics', N'sqlite', N'active', N'{}', NULL,
                 1, NULL, @timestamp, @timestamp, NULL);
            INSERT INTO dbo.database_saved_queries
                (organization_id, query_id, name, connection_id, status, published_version,
                 project_id, row_version, created_at, updated_at, deleted_at)
            VALUES
                (N'org_a', N'query_1', N'Query One', N'conn_1', N'active', 1,
                 NULL, 1, @timestamp, @timestamp, NULL);
            INSERT INTO dbo.database_saved_query_versions
                (organization_id, query_id, version, status, connection_id, project_id,
                 descriptor_hash, sql_text, parameters_json, columns_json, allowed_uses_json,
                 default_row_limit, max_row_limit, timeout_seconds, created_by,
                 created_at, published_at, archived_at)
            VALUES
                (N'org_a', N'query_1', 1, N'published', N'conn_1', NULL,
                 @hash, N'SELECT 1', N'[]', N'[]', N'["read"]',
                 100, 1000, 30, N'principal_a', @timestamp, @timestamp, NULL),
                (N'org_a', N'query_1', 2, N'archived', N'conn_1', NULL,
                 @hash, N'SELECT 2', N'[]', N'[]', N'["read"]',
                 100, 1000, 30, N'principal_a', @timestamp, @timestamp, @timestamp);
            """,
            ("@timestamp", Timestamp),
            ("@hash", ContentHash));

        var duplicate = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.database_connections
                (organization_id, connection_id, name, engine, status, config_json, secret_reference,
                 version, verified_at, created_at, updated_at, deleted_at)
            VALUES
                (N'org_a', N'conn_3', N'warehouse', N'sqlite', N'active', N'{}', NULL,
                 1, NULL, @timestamp, @timestamp, NULL);
            """,
            ("@timestamp", Timestamp)));
        Assert.Contains(duplicate.Number, new[] { 2601, 2627 });

        var retarget = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            "UPDATE dbo.database_saved_queries SET project_id = N'proj_x' WHERE query_id = N'query_1';"));
        Assert.Contains("retargeted", retarget.Message, StringComparison.OrdinalIgnoreCase);
        var archived = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            "UPDATE dbo.database_saved_query_versions SET sql_text = N'SELECT 3' WHERE query_id = N'query_1' AND version = 2;"));
        Assert.Contains("immutable", archived.Message, StringComparison.OrdinalIgnoreCase);
        var immutable = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            "UPDATE dbo.database_saved_query_versions SET sql_text = N'SELECT 4' WHERE query_id = N'query_1' AND version = 1;"));
        Assert.Contains("immutable", immutable.Message, StringComparison.OrdinalIgnoreCase);
        var deletePublished = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            "DELETE FROM dbo.database_saved_query_versions WHERE query_id = N'query_1' AND version = 1;"));
        Assert.Contains("cannot be deleted", deletePublished.Message, StringComparison.OrdinalIgnoreCase);
        var zeroRowVersion = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            "UPDATE dbo.database_saved_queries SET row_version = 0 WHERE query_id = N'query_1';"));
        Assert.Contains("ck_database_saved_queries_5", zeroRowVersion.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Phase3SqlServerFact]
    public async Task Calendar_upgrade_runs_manifest_step_restarts_gate_and_rejects_newer_schema()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        await CronusFlow.Calendar.Data.SqlServer.CalendarSqlServerModuleDatabase.InitializeAsync(
            scope.OwnerOptions,
            CancellationToken.None);
        await using (var connection = await scope.OpenOwnerAsync())
        {
            await ExecuteAsync(connection, "UPDATE dbo.storyforge_schema SET schema_version = 1 WHERE module_name = N'calendar';");
            await ExecuteAsync(connection, "DROP INDEX platform_sync_mappings_org_binding_external ON dbo.platform_sync_mappings;");
        }

        var preUpgrade = await CronusFlow.Calendar.Data.SqlServer.CalendarSqlServerModuleDatabase
            .ValidateCurrentSchemaAsync(scope.OwnerOptions, CancellationToken.None);
        Assert.False(preUpgrade.Valid);

        var initError = await Assert.ThrowsAsync<CronusFlowSchemaException>(() =>
            CronusFlow.Calendar.Data.SqlServer.CalendarSqlServerModuleDatabase.InitializeAsync(
                scope.OwnerOptions,
                CancellationToken.None));
        Assert.Equal("schema_version_unsupported", initError.Code);
        var gateError = await Assert.ThrowsAsync<CronusFlowSchemaException>(() =>
            CronusFlow.Calendar.Data.SqlServer.CalendarSqlServerModuleDatabase.ValidateStartupAsync(
                scope.OwnerOptions,
                Enabled("calendar"),
                CancellationToken.None));
        Assert.Equal("schema_version_unsupported", gateError.Code);

        var manifest = CronusFlow.Calendar.Data.SqlServer.CalendarSqlServerModuleDatabase.CreateManifest();
        Assert.Single(manifest.Steps);
        Assert.NotEmpty(manifest.ManifestHash);
        var snapshotProvider = new CronusFlowSqlServerBackupSnapshotProvider();
        var result = await CronusFlow.Calendar.Data.SqlServer.CalendarSqlServerModuleDatabase.UpgradeAsync(
            scope.OwnerOptions,
            snapshotProvider,
            CancellationToken.None);
        Assert.True(result.Upgraded);
        Assert.Equal(1, result.FromVersion);
        Assert.Equal(2, result.ToVersion);
        Assert.Equal(["calendar_v1_to_v2_org_binding_external"], result.AppliedStepIds);
        Assert.Single(result.AppliedStepChecksums);
        Assert.False(string.IsNullOrWhiteSpace(result.SnapshotReference));
        Assert.True(result.Validation.Valid, result.Validation.Reason);

        var validation = await CronusFlow.Calendar.Data.SqlServer.CalendarSqlServerModuleDatabase
            .ValidateCurrentSchemaAsync(scope.OwnerOptions, CancellationToken.None);
        Assert.True(validation.Valid, validation.Reason);
        await CronusFlow.Calendar.Data.SqlServer.CalendarSqlServerModuleDatabase.ValidateStartupAsync(
            scope.OwnerOptions,
            Enabled("calendar"),
            CancellationToken.None);
        var current = await CronusFlow.Calendar.Data.SqlServer.CalendarSqlServerModuleDatabase.UpgradeAsync(
            scope.OwnerOptions,
            snapshotProvider,
            CancellationToken.None);
        Assert.False(current.Upgraded);
        Assert.Empty(current.AppliedStepIds);

        await using (var connection = await scope.OpenOwnerAsync())
        {
            await ExecuteAsync(connection, "UPDATE dbo.storyforge_schema SET schema_version = 99 WHERE module_name = N'calendar';");
        }

        var newer = await Assert.ThrowsAsync<CronusFlowSchemaException>(() =>
            CronusFlow.Calendar.Data.SqlServer.CalendarSqlServerModuleDatabase.UpgradeAsync(
                scope.OwnerOptions,
                snapshotProvider,
                CancellationToken.None));
        Assert.Equal("schema_version_newer", newer.Code);
    }

    [Phase3SqlServerFact]
    public async Task Backup_snapshot_restore_returns_database_to_pre_upgrade_state()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        await InitializeModuleAsync("calendar", scope.OwnerOptions, CancellationToken.None);
        var snapshotProvider = new CronusFlowSqlServerBackupSnapshotProvider();
        var snapshot = await snapshotProvider.CreateAsync(
            scope.OwnerOptions,
            "calendar",
            CancellationToken.None);
        await using (var connection = await scope.OpenOwnerAsync())
        {
            await ExecuteAsync(connection, "CREATE TABLE dbo._snapshot_marker (id int NOT NULL);");
        }

        SqlConnection.ClearAllPools();
        await snapshotProvider.RestoreAsync(scope.OwnerOptions, snapshot, CancellationToken.None);
        await using (var connection = await scope.OpenOwnerAsync())
        {
            Assert.Equal(
                0,
                await ScalarIntAsync(
                    connection,
                    "SELECT COUNT(*) FROM sys.tables WHERE name = N'_snapshot_marker';"));
        }

        var validation = await ValidateModuleAsync("calendar", scope.OwnerOptions, CancellationToken.None);
        Assert.True(validation.Valid, validation.Reason);
    }

    [Phase3SqlServerFact]
    public async Task Tenant_pool_sets_clears_and_rejects_client_scope_on_every_exit_path()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        await InitializeModuleAsync("operations", scope.OwnerOptions, CancellationToken.None);
        var login = await scope.CreateRoleLoginAsync(CronusFlowSqlServerSchemaObjects.TenantRoleName);
        var tenantOptions = scope.OptionsForLogin(login, maxPoolSize: 1, applicationName: "phase3-pool-clear");
        var pool = new CronusFlowSqlServerTenantPool(
            tenantOptions,
            "operations-clear",
            maxConnections: 2,
            maxConnectionsPerTenant: 1,
            acquisitionTimeout: TimeSpan.FromMilliseconds(250));
        var scopeA = CronusFlowSqlServerTenantScope.FromVerifiedJob("org_a", "job_1", "principal_a");

        var missing = await Assert.ThrowsAsync<CronusFlowSqlServerTenantScopeException>(() =>
            pool.OpenAsync(null, null));
        Assert.Equal("tenant_scope_missing", missing.Code);
        var clientScoped = await Assert.ThrowsAsync<CronusFlowSqlServerTenantScopeException>(() =>
            pool.OpenAsync(scopeA, "org_a"));
        Assert.Equal("client_scope_rejected", clientScoped.Code);
        var invalid = await Assert.ThrowsAsync<CronusFlowSqlServerTenantScopeException>(() =>
            pool.OpenAsync(CronusFlowSqlServerTenantScope.FromVerifiedJob("org_a;drop", "job_1"), null));
        Assert.Equal("tenant_scope_invalid", invalid.Code);

        int sessionSpid;
        await using (var session = await pool.OpenAsync(scopeA, null))
        {
            var context = await ScalarStringPairAsync(
                session.Connection,
                session.Transaction,
                "SELECT CAST(SESSION_CONTEXT(N'organization_id') AS nvarchar(128)), CAST(@@SPID AS nvarchar(32));");
            Assert.Equal("org_a", context.First);
            sessionSpid = int.Parse(context.Second!, System.Globalization.CultureInfo.InvariantCulture);
            await ExecuteAsync(
                session.Connection,
                """
                INSERT INTO dbo.business_event_duplicates
                    (organization_id, event_key, event_type, duplicate_count, first_duplicate_at, last_duplicate_at)
                VALUES (N'org_a', N'pool_commit', N'type', 1, @timestamp, @timestamp);
                """,
                session.Transaction,
                ("@timestamp", Timestamp));
            await session.CommitAsync(CancellationToken.None);
        }

        await using (var raw = new SqlConnection(tenantOptions.CreateConnectionString()))
        {
            await raw.OpenAsync();
            var afterCommit = await ScalarStringPairAsync(
                raw,
                null,
                "SELECT CAST(SESSION_CONTEXT(N'organization_id') AS nvarchar(128)), CAST(@@SPID AS nvarchar(32));");
            Assert.Null(afterCommit.First);
            Assert.Equal(sessionSpid, int.Parse(afterCommit.Second!, System.Globalization.CultureInfo.InvariantCulture));
        }

        await using (var session = await pool.OpenAsync(scopeA, null))
        {
            await ExecuteAsync(
                session.Connection,
                "DELETE FROM dbo.business_event_duplicates WHERE event_key = N'pool_commit';",
                session.Transaction);
            await session.RollbackAsync(CancellationToken.None);
        }

        await using (var raw = new SqlConnection(tenantOptions.CreateConnectionString()))
        {
            await raw.OpenAsync();
            var afterRollback = await ScalarStringPairAsync(
                raw,
                null,
                "SELECT CAST(SESSION_CONTEXT(N'organization_id') AS nvarchar(128)), CAST(@@SPID AS nvarchar(32));");
            Assert.Null(afterRollback.First);
        }

        await using (var session = await pool.OpenAsync(scopeA, null))
        {
            _ = await ScalarIntAsync(
                session.Connection,
                "SELECT COUNT(*) FROM dbo.business_event_duplicates;",
                session.Transaction);
            // Dispose without commit simulates an exception path.
        }

        await using (var raw = new SqlConnection(tenantOptions.CreateConnectionString()))
        {
            await raw.OpenAsync();
            Assert.Null(await ScalarStringAsync(
                raw,
                "SELECT CAST(SESSION_CONTEXT(N'organization_id') AS nvarchar(128));"));
        }
    }

    [Phase3SqlServerFact]
    public async Task Tenant_pool_caps_exhaustion_concurrency_and_hosted_context_integration()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        await InitializeModuleAsync("operations", scope.OwnerOptions, CancellationToken.None);
        var login = await scope.CreateRoleLoginAsync(CronusFlowSqlServerSchemaObjects.TenantRoleName);
        var poolOptions = scope.OptionsForLogin(login, maxPoolSize: 5, applicationName: "phase3-pool-caps");
        var pool = new CronusFlowSqlServerTenantPool(
            poolOptions,
            "operations-caps",
            maxConnections: 2,
            maxConnectionsPerTenant: 1,
            acquisitionTimeout: TimeSpan.FromMilliseconds(200));
        var context = new TenantContext
        {
            OrganizationId = "org_a",
            AccountId = "acct_a",
            PrincipalId = "principal_a",
            PrincipalType = HostedPrincipalTypes.CustomerUser,
            RequestId = "req_1",
            JobId = "job_1",
        };
        using var ambient = TenantContextScope.Begin(context);
        var scopeA = CronusFlowSqlServerTenantScope.FromCurrentTenantContext();
        var scopeB = CronusFlowSqlServerTenantScope.FromVerifiedJob("org_b", "job_2", "principal_b");

        await using var sessionA = await pool.OpenAsync(scopeA, null);
        var exhaustedTenant = await Assert.ThrowsAsync<CronusFlowSqlServerPoolException>(() =>
            pool.OpenAsync(scopeA, null));
        Assert.Equal("tenant_connection_cap", exhaustedTenant.Code);

        var sessionB = await pool.OpenAsync(scopeB, null);
        try
        {
            var exhaustedService = await Assert.ThrowsAsync<CronusFlowSqlServerPoolException>(() =>
                pool.OpenAsync(CronusFlowSqlServerTenantScope.FromVerifiedJob("org_c", "job_3"), null));
            Assert.Equal("connection_pool_exhausted", exhaustedService.Code);

            Assert.Equal(
                "org_a|principal_a|job_1",
                await ScalarStringAsync(
                    sessionA.Connection,
                    """
                    SELECT CAST(SESSION_CONTEXT(N'organization_id') AS nvarchar(128)) + N'|'
                         + CAST(SESSION_CONTEXT(N'actor_user_id') AS nvarchar(128)) + N'|'
                         + CAST(SESSION_CONTEXT(N'job_id') AS nvarchar(128));
                    """,
                    sessionA.Transaction));
            Assert.Equal(
                "org_b|principal_b|job_2",
                await ScalarStringAsync(
                    sessionB.Connection,
                    """
                    SELECT CAST(SESSION_CONTEXT(N'organization_id') AS nvarchar(128)) + N'|'
                         + CAST(SESSION_CONTEXT(N'actor_user_id') AS nvarchar(128)) + N'|'
                         + CAST(SESSION_CONTEXT(N'job_id') AS nvarchar(128));
                    """,
                    sessionB.Transaction));
        }
        finally
        {
            await sessionB.DisposeAsync();
        }

        await using var replacement = await pool.OpenAsync(
            CronusFlowSqlServerTenantScope.FromVerifiedJob("org_c", "job_3"),
            null);
        await replacement.RollbackAsync(CancellationToken.None);
        await sessionA.RollbackAsync(CancellationToken.None);

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pool.OpenAsync(scopeA, null, cancelled.Token));
        await using var afterCancel = await pool.OpenAsync(scopeA, null);
        await afterCancel.RollbackAsync(CancellationToken.None);
    }

    [Phase3SqlServerFact]
    public async Task Tenant_pool_waits_for_same_tenant_release_within_timeout()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        await InitializeModuleAsync("operations", scope.OwnerOptions, CancellationToken.None);
        var login = await scope.CreateRoleLoginAsync(CronusFlowSqlServerSchemaObjects.TenantRoleName);
        var poolOptions = scope.OptionsForLogin(login, maxPoolSize: 5, applicationName: "phase3-pool-wait");
        var pool = new CronusFlowSqlServerTenantPool(
            poolOptions,
            "operations-wait",
            maxConnections: 2,
            maxConnectionsPerTenant: 1,
            acquisitionTimeout: TimeSpan.FromSeconds(2));
        var tenantScope = CronusFlowSqlServerTenantScope.FromVerifiedJob("org_a", "job_1", "principal_a");
        await using var active = await pool.OpenAsync(tenantScope, null);
        var waiting = pool.OpenAsync(tenantScope, null);
        await Task.Delay(100);
        await active.RollbackAsync(CancellationToken.None);
        await using var acquired = await waiting;
        Assert.Equal("org_a", acquired.Scope.OrganizationId);
        await acquired.RollbackAsync(CancellationToken.None);
    }

    [Phase3SqlServerFact]
    public void Manifest_checksum_and_hash_are_deterministic_and_sensitive_to_sql()
    {
        var first = CronusFlow.Calendar.Data.SqlServer.CalendarSqlServerModuleDatabase.CreateManifest();
        var second = CronusFlow.Calendar.Data.SqlServer.CalendarSqlServerModuleDatabase.CreateManifest();
        Assert.Equal(first.ManifestHash, second.ManifestHash);
        Assert.Equal(first.Steps[0].Checksum, second.Steps[0].Checksum);

        var changed = new CronusFlowSqlServerSchemaManifest(
            "calendar",
            2,
            [
                new CronusFlowSqlServerUpgradeStep(
                    first.Steps[0].Id,
                    1,
                    2,
                    first.Steps[0].Description,
                    first.Steps[0].Sql + "\n-- changed"),
            ]);
        Assert.NotEqual(first.ManifestHash, changed.ManifestHash);
        Assert.NotEqual(first.Steps[0].Checksum, changed.Steps[0].Checksum);
    }

    [Phase3SqlServerFact]
    public async Task Hosted_module_flags_are_disabled_by_default_and_fail_closed()
    {
        var none = new Func<string, string?>(_ => null);
        Assert.False(CronusFlow.Platform.Data.SqlServer.PlatformSqlServerModuleDatabase.IsHostedEnabled(none));
        Assert.False(CronusFlow.Workforce.Data.SqlServer.WorkforceSqlServerModuleDatabase.IsHostedEnabled(none));
        Assert.False(CronusFlow.Operations.Data.SqlServer.OperationsSqlServerModuleDatabase.IsHostedEnabled(none));
        Assert.False(CronusFlow.Calendar.Data.SqlServer.CalendarSqlServerModuleDatabase.IsHostedEnabled(none));
        Assert.False(CronusFlow.Email.Data.SqlServer.EmailSqlServerModuleDatabase.IsHostedEnabled(none));
        Assert.False(CronusFlow.Databases.Data.SqlServer.DatabasesSqlServerModuleDatabase.IsHostedEnabled(none));
        Assert.False(CronusFlow.Reporting.Data.SqlServer.ReportingSqlServerModuleDatabase.IsHostedEnabled(none));
        Assert.False(CronusFlow.Webhooks.Data.SqlServer.WebhooksSqlServerModuleDatabase.IsHostedEnabled(none));
        Assert.False(CronusFlowHostedModuleFlags.IsEnabled("unknown", none));
        Assert.False(CronusFlowHostedModuleFlags.IsEnabled("workforce", variable =>
            variable == CronusFlowHostedModuleFlags.VariableName("platform") ? "true" : null));

        var disabled = Assert.Throws<CronusFlowSchemaException>(() =>
            CronusFlowHostedModuleFlags.EnsureEnabled("workforce", none));
        Assert.Equal("hosted_module_disabled", disabled.Code);
        CronusFlowHostedModuleFlags.EnsureEnabled("workforce", variable =>
            variable == CronusFlowHostedModuleFlags.VariableName("workforce") ? "true" : null);

        var options = new CronusFlowSqlServerOptions(
            "127.0.0.1",
            1433,
            "unused",
            "unused",
            "unused",
            encrypt: false);
        Func<CronusFlowSqlServerOptions, Func<string, string?>?, CancellationToken, Task>[] startupGates =
        [
            (o, e, c) => CronusFlow.Platform.Data.SqlServer.PlatformSqlServerModuleDatabase.ValidateStartupAsync(o, e, c),
            (o, e, c) => CronusFlow.Workforce.Data.SqlServer.WorkforceSqlServerModuleDatabase.ValidateStartupAsync(o, e, c),
            (o, e, c) => CronusFlow.Operations.Data.SqlServer.OperationsSqlServerModuleDatabase.ValidateStartupAsync(o, e, c),
            (o, e, c) => CronusFlow.Calendar.Data.SqlServer.CalendarSqlServerModuleDatabase.ValidateStartupAsync(o, e, c),
            (o, e, c) => CronusFlow.Email.Data.SqlServer.EmailSqlServerModuleDatabase.ValidateStartupAsync(o, e, c),
            (o, e, c) => CronusFlow.Databases.Data.SqlServer.DatabasesSqlServerModuleDatabase.ValidateStartupAsync(o, e, c),
            (o, e, c) => CronusFlow.Reporting.Data.SqlServer.ReportingSqlServerModuleDatabase.ValidateStartupAsync(o, e, c),
            (o, e, c) => CronusFlow.Webhooks.Data.SqlServer.WebhooksSqlServerModuleDatabase.ValidateStartupAsync(o, e, c),
        ];
        foreach (var startupGate in startupGates)
        {
            var blocked = await Assert.ThrowsAsync<CronusFlowSchemaException>(() =>
                startupGate(options, none, CancellationToken.None));
            Assert.Equal("hosted_module_disabled", blocked.Code);
        }
    }

    [Phase3SqlServerFact]
    public async Task Startup_gate_rejects_changed_schema_at_current_version()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        await InitializeModuleAsync("workforce", scope.OwnerOptions, CancellationToken.None);
        await using (var connection = await scope.OpenOwnerAsync())
        {
            await ExecuteAsync(connection, "DROP TRIGGER dbo.agent_lifecycle_events_no_delete;");
        }

        var failed = await Assert.ThrowsAsync<CronusFlowSchemaException>(() =>
            CronusFlow.Workforce.Data.SqlServer.WorkforceSqlServerModuleDatabase.ValidateStartupAsync(
                scope.OwnerOptions,
                Enabled("workforce"),
                CancellationToken.None));
        Assert.Equal("schema_invalid", failed.Code);
    }

    [Phase3SqlServerFact]
    public async Task Schema_validator_rejects_with_grant_option_on_runtime_role()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        await InitializeModuleAsync("workforce", scope.OwnerOptions, CancellationToken.None);
        await using (var connection = await scope.OpenOwnerAsync())
        {
            await ExecuteAsync(
                connection,
                """
                REVOKE SELECT ON dbo.human_members FROM storyforge_tenant_app;
                GRANT SELECT ON dbo.human_members TO storyforge_tenant_app WITH GRANT OPTION;
                """);
        }

        var validation = await ValidateModuleAsync("workforce", scope.OwnerOptions, CancellationToken.None);
        Assert.False(validation.Valid);
        Assert.Contains("permission", validation.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Phase3SqlServerFact]
    public async Task Schema_validator_detects_identity_change()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        await InitializeModuleAsync("operations", scope.OwnerOptions, CancellationToken.None);
        await using (var connection = await scope.OpenOwnerAsync())
        {
            await ExecuteAsync(
                connection,
                """
                ALTER TABLE dbo.integration_inbound_receipts DROP COLUMN payload_bytes;
                ALTER TABLE dbo.integration_inbound_receipts ADD payload_bytes bigint IDENTITY(1, 1) NOT NULL;
                """);
        }

        var validation = await ValidateModuleAsync("operations", scope.OwnerOptions, CancellationToken.None);
        Assert.False(validation.Valid);
        Assert.Contains("identity", validation.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Phase3SqlServerFact]
    public async Task Schema_validator_detects_foreign_key_update_action_change()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        await InitializeModuleAsync("workforce", scope.OwnerOptions, CancellationToken.None);
        await using (var connection = await scope.OpenOwnerAsync())
        {
            await ExecuteAsync(
                connection,
                """
                DECLARE @fk sysname, @table sysname, @principal sysname, @sql nvarchar(max);
                SELECT TOP (1)
                    @fk = fk.name,
                    @table = t.name,
                    @principal = pt.name
                FROM sys.foreign_keys AS fk
                JOIN sys.tables AS t ON t.object_id = fk.parent_object_id
                JOIN sys.tables AS pt ON pt.object_id = fk.referenced_object_id
                WHERE t.name = N'member_contact_points';
                SET @sql = N'ALTER TABLE dbo.' + QUOTENAME(@table)
                    + N' DROP CONSTRAINT ' + QUOTENAME(@fk) + N';';
                EXEC(@sql);
                SET @sql = N'ALTER TABLE dbo.' + QUOTENAME(@table)
                    + N' ADD CONSTRAINT ' + QUOTENAME(@fk)
                    + N' FOREIGN KEY ([organization_id], [member_id])
                       REFERENCES dbo.' + QUOTENAME(@principal)
                    + N' ([organization_id], [member_id]) ON DELETE NO ACTION ON UPDATE CASCADE;';
                EXEC(@sql);
                """);
        }

        var validation = await ValidateModuleAsync("workforce", scope.OwnerOptions, CancellationToken.None);
        Assert.False(validation.Valid);
        Assert.Contains("foreign key", validation.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Phase3SqlServerFact]
    public async Task Schema_validator_detects_computed_column_definition_change()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        await InitializeModuleAsync("operations", scope.OwnerOptions, CancellationToken.None);
        await using (var connection = await scope.OpenOwnerAsync())
        {
            await ExecuteAsync(
                connection,
                """
                DROP INDEX operation_links_unique_target ON dbo.operation_links;
                ALTER TABLE dbo.operation_links DROP COLUMN target_version_key;
                ALTER TABLE dbo.operation_links ADD target_version_key AS (COALESCE([target_version], 1)) PERSISTED;
                """);
        }

        var validation = await ValidateModuleAsync("operations", scope.OwnerOptions, CancellationToken.None);
        Assert.False(validation.Valid);
        Assert.Contains("computed", validation.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Phase3SqlServerFact]
    public void Manifests_declare_sqlserver_provider_version_and_ordered_upgrade_chain()
    {
        var manifests = new[]
        {
            CronusFlow.Platform.Data.SqlServer.PlatformSqlServerModuleDatabase.CreateManifest(),
            CronusFlow.Workforce.Data.SqlServer.WorkforceSqlServerModuleDatabase.CreateManifest(),
            CronusFlow.Operations.Data.SqlServer.OperationsSqlServerModuleDatabase.CreateManifest(),
            CronusFlow.Calendar.Data.SqlServer.CalendarSqlServerModuleDatabase.CreateManifest(),
            CronusFlow.Email.Data.SqlServer.EmailSqlServerModuleDatabase.CreateManifest(),
            CronusFlow.Databases.Data.SqlServer.DatabasesSqlServerModuleDatabase.CreateManifest(),
            CronusFlow.Reporting.Data.SqlServer.ReportingSqlServerModuleDatabase.CreateManifest(),
            CronusFlow.Webhooks.Data.SqlServer.WebhooksSqlServerModuleDatabase.CreateManifest(),
        };
        foreach (var manifest in manifests)
        {
            Assert.Equal("sqlserver", manifest.Provider);
            Assert.True(manifest.SchemaVersion >= 1);
            Assert.False(string.IsNullOrWhiteSpace(manifest.ManifestHash));
            Assert.NotNull(manifest.GetUpgradePath(manifest.SchemaVersion));
        }

        var calendar = CronusFlow.Calendar.Data.SqlServer.CalendarSqlServerModuleDatabase.CreateManifest();
        var path = calendar.GetUpgradePath(1);
        Assert.Single(path);
        Assert.Equal(1, path[0].FromVersion);
        Assert.Equal(2, path[0].ToVersion);
        var newer = Assert.Throws<CronusFlowSchemaException>(() => calendar.GetUpgradePath(3));
        Assert.Equal("schema_version_newer", newer.Code);

        var gap = new CronusFlowSqlServerSchemaManifest("calendar", 2);
        var missing = Assert.Throws<CronusFlowSchemaException>(() => gap.GetUpgradePath(1));
        Assert.Equal("schema_upgrade_missing", missing.Code);

        var sqliteDescriptor = CronusFlow.Platform.Data.PlatformModuleDatabase.CreateDescriptor();
        var mismatch = Assert.Throws<CronusFlowSchemaException>(() =>
            CronusFlowSqlServerSchemaManifest.ValidateCompatibility(
                sqliteDescriptor,
                CronusFlow.Platform.Data.SqlServer.PlatformSqlServerModuleDatabase.Definition,
                CronusFlow.Platform.Data.SqlServer.PlatformSqlServerModuleDatabase.CreateManifest()));
        Assert.Equal("schema_provider_mismatch", mismatch.Code);
    }

    [Phase3SqlServerFact]
    public async Task Schema_initialization_lock_times_out_and_releases_cleanly()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        var options = scope.OwnerOptions;
        var provider = new CronusFlow.Workforce.Data.SqlServer.WorkforceSqlServerProvider(options);
        var descriptor = CronusFlow.Workforce.Data.SqlServer.WorkforceSqlServerModuleDatabase.CreateDescriptor(provider);
        await using (var lockConnection = await scope.OpenOwnerAsync())
        {
            using var held = await CronusFlowSqlServerSchemaRunner.AcquireLockAsync(
                lockConnection,
                CronusFlow.Workforce.Data.SqlServer.WorkforceSqlServerModuleDatabase.Definition.LockResource,
                CronusFlowSqlServerSchemaRunner.LockTimeoutMilliseconds,
                CancellationToken.None);
            var busy = await Assert.ThrowsAsync<CronusFlowSchemaException>(() =>
                CronusFlowSqlServerSchemaRunner.InitializeAsync(
                    options,
                    descriptor,
                    CronusFlow.Workforce.Data.SqlServer.WorkforceSqlServerModuleDatabase.Definition,
                    CronusFlow.Workforce.Data.SqlServer.WorkforceSqlServerModuleDatabase.CreateManifest(),
                    100,
                    CancellationToken.None));
            Assert.Equal("schema_lock_busy", busy.Code);
        }

        var initialized = await CronusFlow.Workforce.Data.SqlServer.WorkforceSqlServerModuleDatabase
            .InitializeAsync(options, CancellationToken.None);
        Assert.Equal(CronusFlowSchemaInitializationKind.Created, initialized.Kind);
    }

    [Phase3SqlServerFact]
    public async Task Upgrade_validator_gate_rolls_back_an_invalid_step()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        await CronusFlow.Calendar.Data.SqlServer.CalendarSqlServerModuleDatabase.InitializeAsync(
            scope.OwnerOptions,
            CancellationToken.None);
        await using (var connection = await scope.OpenOwnerAsync())
        {
            await ExecuteAsync(connection, "UPDATE dbo.storyforge_schema SET schema_version = 1 WHERE module_name = N'calendar';");
            await ExecuteAsync(connection, "DROP INDEX platform_sync_mappings_org_binding_external ON dbo.platform_sync_mappings;");
        }

        var options = scope.OwnerOptions;
        var provider = new CronusFlow.Calendar.Data.SqlServer.CalendarSqlServerProvider(options);
        var descriptor = CronusFlow.Calendar.Data.SqlServer.CalendarSqlServerModuleDatabase.CreateDescriptor(provider);
        var invalidManifest = new CronusFlowSqlServerSchemaManifest(
            CronusFlow.Calendar.Data.SqlServer.CalendarSqlServerModuleDatabase.ModuleName,
            2,
            [
                new CronusFlowSqlServerUpgradeStep("invalid_v1_to_v2", 1, 2, "No schema change.", "SELECT 1;"),
            ]);
        var invalid = await Assert.ThrowsAsync<CronusFlowSchemaException>(() =>
            CronusFlowSqlServerSchemaUpgradeRunner.UpgradeAsync(
                options,
                descriptor,
                CronusFlow.Calendar.Data.SqlServer.CalendarSqlServerModuleDatabase.Definition,
                invalidManifest,
                new CronusFlowSqlServerBackupSnapshotProvider(),
                CancellationToken.None));
        Assert.Equal("schema_invalid", invalid.Code);

        await using var verify = await scope.OpenOwnerAsync();
        Assert.Equal(
            1,
            await ScalarIntAsync(
                verify,
                "SELECT schema_version FROM dbo.storyforge_schema WHERE module_name = N'calendar';"));
        Assert.Equal(
            0,
            await ScalarIntAsync(
                verify,
                """
                SELECT COUNT(*)
                FROM sys.indexes AS i
                JOIN sys.tables AS t ON t.object_id = i.object_id
                WHERE t.name = N'platform_sync_mappings'
                  AND i.name = N'platform_sync_mappings_org_binding_external';
                """));
    }

    [Phase3SqlServerFact]
    public async Task Email_connection_name_unique_index_is_case_insensitive()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        await InitializeModuleAsync("email", scope.OwnerOptions, CancellationToken.None);
        await using var connection = await scope.OpenOwnerAsync();
        await SetOwnerContextAsync(connection, "org_a");
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.email_connections
                (organization_id, connection_id, name, provider_kind, status, config_json,
                 secret_reference, granted_scopes_json, capabilities_json, account_label,
                 version, verified_at, last_verified_at, last_error_code, created_at, updated_at, revoked_at)
            VALUES
                (N'org_a', N'conn_1', N'Mailbox', N'local_smtp_imap', N'pending', N'{}',
                 N'vault://email/conn_1', N'[]', N'[]', NULL,
                 1, NULL, NULL, NULL, @timestamp, @timestamp, NULL);
            """,
            ("@timestamp", Timestamp));
        var duplicate = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.email_connections
                (organization_id, connection_id, name, provider_kind, status, config_json,
                 secret_reference, granted_scopes_json, capabilities_json, account_label,
                 version, verified_at, last_verified_at, last_error_code, created_at, updated_at, revoked_at)
            VALUES
                (N'org_a', N'conn_2', N'mailbox', N'local_smtp_imap', N'pending', N'{}',
                 N'vault://email/conn_2', N'[]', N'[]', NULL,
                 1, NULL, NULL, NULL, @timestamp, @timestamp, NULL);
            """,
            ("@timestamp", Timestamp)));
        Assert.Contains(duplicate.Number, new[] { 2601, 2627 });
    }

    [Phase3SqlServerFact]
    public async Task Operations_idempotency_keys_are_scoped_by_tenant()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        await InitializeModuleAsync("operations", scope.OwnerOptions, CancellationToken.None);
        await using var connection = await scope.OpenOwnerAsync();
        await SetOwnerContextAsync(connection, "org_a");
        var insert = """
            INSERT INTO dbo.operations_idempotency_keys
                (organization_id, idempotency_key, request_fingerprint, response_status,
                 response_content_type, response_location, response_body, resource_id, created_at)
            VALUES (N'org_a', N'key_1', N'fp_1', N'200', N'application/json', NULL, NULL, NULL, @timestamp);
            """;
        await ExecuteAsync(connection, insert, ("@timestamp", Timestamp));
        var duplicate = await Assert.ThrowsAsync<SqlException>(() =>
            ExecuteAsync(connection, insert, ("@timestamp", Timestamp)));
        Assert.Contains(duplicate.Number, new[] { 2601, 2627 });

        await SetOwnerContextAsync(connection, "org_b");
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.operations_idempotency_keys
                (organization_id, idempotency_key, request_fingerprint, response_status,
                 response_content_type, response_location, response_body, resource_id, created_at)
            VALUES (N'org_b', N'key_1', N'fp_1', N'200', N'application/json', NULL, NULL, NULL, @timestamp);
            """,
            ("@timestamp", Timestamp));
    }

    [Phase3SqlServerFact]
    public async Task Reporting_triggers_tenant_keys_and_unscoped_cleanup_table_are_enforced()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        await InitializeModuleAsync("reporting", scope.OwnerOptions, CancellationToken.None);
        await using var connection = await scope.OpenOwnerAsync();
        await SetOwnerContextAsync(connection, "org_a");
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.report_definition_versions
                (organization_id, report_key, version, status, definition_json,
                 created_at, updated_at, published_at, archived_at)
            VALUES (N'org_a', N'rep_1', 1, N'draft', N'{}', @timestamp, @timestamp, NULL, NULL);
            """,
            ("@timestamp", Timestamp));
        await ExecuteAsync(
            connection,
            "UPDATE dbo.report_definition_versions SET status = N'published', published_at = @timestamp "
            + "WHERE organization_id = N'org_a' AND report_key = N'rep_1' AND version = 1;",
            ("@timestamp", Timestamp));
        var rollback = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            "UPDATE dbo.report_definition_versions SET status = N'draft' "
            + "WHERE organization_id = N'org_a' AND report_key = N'rep_1' AND version = 1;"));
        Assert.Contains("cannot return to draft", rollback.Message, StringComparison.OrdinalIgnoreCase);
        var immutable = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            "UPDATE dbo.report_definition_versions SET definition_json = N'{\"changed\":true}' "
            + "WHERE organization_id = N'org_a' AND report_key = N'rep_1' AND version = 1;"));
        Assert.Contains("immutable", immutable.Message, StringComparison.OrdinalIgnoreCase);
        var deletePublished = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            "DELETE FROM dbo.report_definition_versions "
            + "WHERE organization_id = N'org_a' AND report_key = N'rep_1' AND version = 1;"));
        Assert.Contains("immutable", deletePublished.Message, StringComparison.OrdinalIgnoreCase);
        var insertPublished = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.report_definition_versions
                (organization_id, report_key, version, status, definition_json,
                 created_at, updated_at, published_at, archived_at)
            VALUES (N'org_a', N'rep_1', 2, N'published', N'{}', @timestamp, @timestamp, @timestamp, NULL);
            """,
            ("@timestamp", Timestamp)));
        Assert.Contains("must start as drafts", insertPublished.Message, StringComparison.OrdinalIgnoreCase);

        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.report_template_versions
                (organization_id, template_key, version, status, template_json,
                 created_at, updated_at, published_at, archived_at)
            VALUES (N'org_a', N'tpl_1', 1, N'draft', N'{}', @timestamp, @timestamp, NULL, NULL);
            """,
            ("@timestamp", Timestamp));
        await ExecuteAsync(
            connection,
            "UPDATE dbo.report_template_versions SET status = N'published', published_at = @timestamp "
            + "WHERE organization_id = N'org_a' AND template_key = N'tpl_1' AND version = 1;",
            ("@timestamp", Timestamp));
        var templateImmutable = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            "UPDATE dbo.report_template_versions SET template_json = N'{\"changed\":true}' "
            + "WHERE organization_id = N'org_a' AND template_key = N'tpl_1' AND version = 1;"));
        Assert.Contains("immutable", templateImmutable.Message, StringComparison.OrdinalIgnoreCase);

        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.report_generation_jobs
                (organization_id, generation_id, project_id, report_key, definition_version,
                 template_key, template_version, format, idempotency_key, request_fingerprint,
                 review_policy, state, max_attempts, created_at, updated_at)
            VALUES (N'org_a', N'gen_a1', NULL, N'rep_1', 1, N'tpl_1', 1, N'pdf',
                    N'idem_1', N'fp_1', N'none', N'queued', 3, @timestamp, @timestamp);
            """,
            ("@timestamp", Timestamp));
        var duplicateJob = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.report_generation_jobs
                (organization_id, generation_id, project_id, report_key, definition_version,
                 template_key, template_version, format, idempotency_key, request_fingerprint,
                 review_policy, state, max_attempts, created_at, updated_at)
            VALUES (N'org_a', N'gen_a2', NULL, N'rep_1', 1, N'tpl_1', 1, N'pdf',
                    N'idem_1', N'fp_2', N'none', N'queued', 3, @timestamp, @timestamp);
            """,
            ("@timestamp", Timestamp)));
        Assert.Contains(duplicateJob.Number, new[] { 2601, 2627 });
        await SetOwnerContextAsync(connection, "org_b");
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.report_generation_jobs
                (organization_id, generation_id, project_id, report_key, definition_version,
                 template_key, template_version, format, idempotency_key, request_fingerprint,
                 review_policy, state, max_attempts, created_at, updated_at)
            VALUES (N'org_b', N'gen_b1', NULL, N'rep_1', 1, N'tpl_1', 1, N'pdf',
                    N'idem_1', N'fp_1', N'none', N'queued', 3, @timestamp, @timestamp);
            """,
            ("@timestamp", Timestamp));

        var tenantLogin = await scope.CreateRoleLoginAsync(CronusFlowSqlServerSchemaObjects.TenantRoleName);
        await using var tenant = new SqlConnection(scope.OptionsForLogin(tenantLogin).CreateConnectionString());
        await tenant.OpenAsync();
        await ExecuteAsync(
            tenant,
            "INSERT INTO dbo.reporting_cleanup_state (id, last_cleanup_at) VALUES (1, @timestamp);",
            ("@timestamp", Timestamp));
        Assert.Equal(1, await ScalarIntAsync(tenant, "SELECT COUNT(*) FROM dbo.reporting_cleanup_state;"));
        Assert.Equal(0, await ScalarIntAsync(tenant, "SELECT COUNT(*) FROM dbo.report_definitions;"));
    }

    [Phase3SqlServerFact]
    public async Task Webhooks_unique_indexes_duplicate_delivery_guards_and_rls_paths_are_enforced()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        await InitializeModuleAsync("webhooks", scope.OwnerOptions, CancellationToken.None);
        await using var connection = await scope.OpenOwnerAsync();
        await SetOwnerContextAsync(connection, "org_a");
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.webhook_subscriptions
                (organization_id, subscription_id, name, project_id, target_url, event_types_json,
                 schema_version, secret_reference, status, version, secret_updated_at,
                 created_at, updated_at, deleted_at)
            VALUES (N'org_a', N'sub_1', N'Billing Alerts', NULL, N'https://example.test/billing',
                    N'["workflow.completed"]', 1, N'vault://webhooks/subscriptions/sub_1',
                    N'active', 1, NULL, @timestamp, @timestamp, NULL);
            INSERT INTO dbo.webhook_inbound_endpoints
                (organization_id, endpoint_id, name, project_id, workflow_id, workflow_version,
                 service_identity_id, input_mapping_json, secret_reference, status,
                 max_body_bytes, rate_limit_per_minute, replay_window_seconds, version,
                 secret_updated_at, created_at, updated_at, deleted_at)
            VALUES (N'org_a', N'ep_1', N'Inbound One', N'proj_1', N'wf_1', N'v1',
                    N'svc_1', N'{}', N'vault://webhooks/inbound/ep_1', N'active',
                    1024, 60, 300, 1, NULL, @timestamp, @timestamp, NULL);
            """,
            ("@timestamp", Timestamp));
        var duplicateSubscription = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.webhook_subscriptions
                (organization_id, subscription_id, name, project_id, target_url, event_types_json,
                 schema_version, secret_reference, status, version, secret_updated_at,
                 created_at, updated_at, deleted_at)
            VALUES (N'org_a', N'sub_2', N'billing alerts', NULL, N'https://example.test/billing2',
                    N'["workflow.completed"]', 1, N'vault://webhooks/subscriptions/sub_2',
                    N'active', 1, NULL, @timestamp, @timestamp, NULL);
            """,
            ("@timestamp", Timestamp)));
        Assert.Contains(duplicateSubscription.Number, new[] { 2601, 2627 });
        var duplicateEndpoint = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.webhook_inbound_endpoints
                (organization_id, endpoint_id, name, project_id, workflow_id, workflow_version,
                 service_identity_id, input_mapping_json, secret_reference, status,
                 max_body_bytes, rate_limit_per_minute, replay_window_seconds, version,
                 secret_updated_at, created_at, updated_at, deleted_at)
            VALUES (N'org_a', N'ep_2', N'inbound one', N'proj_1', N'wf_1', N'v1',
                    N'svc_1', N'{}', N'vault://webhooks/inbound/ep_2', N'active',
                    1024, 60, 300, 1, NULL, @timestamp, @timestamp, NULL);
            """,
            ("@timestamp", Timestamp)));
        Assert.Contains(duplicateEndpoint.Number, new[] { 2601, 2627 });

        await ExecuteAsync(
            connection,
            """
            UPDATE dbo.webhook_subscriptions
            SET status = N'deleted', deleted_at = @timestamp
            WHERE organization_id = N'org_a' AND subscription_id = N'sub_1';
            INSERT INTO dbo.webhook_subscriptions
                (organization_id, subscription_id, name, project_id, target_url, event_types_json,
                 schema_version, secret_reference, status, version, secret_updated_at,
                 created_at, updated_at, deleted_at)
            VALUES (N'org_a', N'sub_2', N'billing alerts', NULL, N'https://example.test/billing2',
                    N'["workflow.completed"]', 1, N'vault://webhooks/subscriptions/sub_2',
                    N'active', 1, NULL, @timestamp, @timestamp, NULL);
            """,
            ("@timestamp", Timestamp));

        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.webhook_inbound_receipts
                (receipt_id, organization_id, endpoint_id, event_id, status, reason_code,
                 payload_hash, payload_bytes, trigger_id, received_at, expires_at)
            VALUES (N'receipt_1', N'org_a', N'ep_1', N'evt_1', N'accepted', NULL,
                    @hash, 64, N'trig_1', @timestamp, @timestamp);
            """,
            ("@timestamp", Timestamp),
            ("@hash", ContentHash));
        var duplicateReceipt = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.webhook_inbound_receipts
                (receipt_id, organization_id, endpoint_id, event_id, status, reason_code,
                 payload_hash, payload_bytes, trigger_id, received_at, expires_at)
            VALUES (N'receipt_2', N'org_a', N'ep_1', N'evt_1', N'accepted', NULL,
                    @hash, 64, N'trig_2', @timestamp, @timestamp);
            """,
            ("@timestamp", Timestamp),
            ("@hash", ContentHash)));
        Assert.Contains(duplicateReceipt.Number, new[] { 2601, 2627 });
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.webhook_inbound_receipts
                (receipt_id, organization_id, endpoint_id, event_id, status, reason_code,
                 payload_hash, payload_bytes, trigger_id, received_at, expires_at)
            VALUES
                (N'receipt_3', N'org_a', N'ep_1', N'evt_1', N'rejected', N'invalid_signature',
                 NULL, NULL, NULL, @timestamp, @timestamp),
                (N'receipt_4', N'org_a', N'ep_1', N'evt_1', N'rejected', N'replay_window',
                 NULL, NULL, NULL, @timestamp, @timestamp);
            """,
            ("@timestamp", Timestamp));

        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.webhook_deliveries
                (delivery_id, organization_id, subscription_id, event_id, idempotency_key, status,
                 attempts, timeout_seconds, lease_owner, lease_expires_at, next_attempt_at,
                 last_error_code, last_error, response_status, created_at, updated_at,
                 completed_at, expires_at)
            VALUES (N'del_1', N'org_a', N'sub_2', N'evt_1', N'idem_1', N'pending',
                    0, 10, NULL, NULL, @timestamp, NULL, NULL, NULL,
                    @timestamp, @timestamp, NULL, @timestamp);
            """,
            ("@timestamp", Timestamp));
        var duplicateDelivery = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.webhook_deliveries
                (delivery_id, organization_id, subscription_id, event_id, idempotency_key, status,
                 attempts, timeout_seconds, lease_owner, lease_expires_at, next_attempt_at,
                 last_error_code, last_error, response_status, created_at, updated_at,
                 completed_at, expires_at)
            VALUES (N'del_2', N'org_a', N'sub_2', N'evt_1', N'idem_2', N'pending',
                    0, 10, NULL, NULL, @timestamp, NULL, NULL, NULL,
                    @timestamp, @timestamp, NULL, @timestamp);
            """,
            ("@timestamp", Timestamp)));
        Assert.Contains(duplicateDelivery.Number, new[] { 2601, 2627 });
        var duplicateIdempotency = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.webhook_deliveries
                (delivery_id, organization_id, subscription_id, event_id, idempotency_key, status,
                 attempts, timeout_seconds, lease_owner, lease_expires_at, next_attempt_at,
                 last_error_code, last_error, response_status, created_at, updated_at,
                 completed_at, expires_at)
            VALUES (N'del_3', N'org_a', N'sub_2', N'evt_2', N'idem_1', N'pending',
                    0, 10, NULL, NULL, @timestamp, NULL, NULL, NULL,
                    @timestamp, @timestamp, NULL, @timestamp);
            """,
            ("@timestamp", Timestamp)));
        Assert.Contains(duplicateIdempotency.Number, new[] { 2601, 2627 });

        var tenantLogin = await scope.CreateRoleLoginAsync(CronusFlowSqlServerSchemaObjects.TenantRoleName);
        await using var tenant = new SqlConnection(scope.OptionsForLogin(tenantLogin).CreateConnectionString());
        await tenant.OpenAsync();
        await CronusFlowSqlServerTenantContext.SetAsync(
            tenant,
            CronusFlowSqlServerTenantScope.FromVerifiedJob("org_a", "job_1", "principal_a"));
        Assert.Equal(2, await ScalarIntAsync(tenant, "SELECT COUNT(*) FROM dbo.webhook_subscriptions;"));
        Assert.Equal(1, await ScalarIntAsync(tenant, "SELECT COUNT(*) FROM dbo.webhook_inbound_endpoints;"));
        Assert.Equal(1, await ScalarIntAsync(
            tenant,
            "SELECT COUNT(*) FROM dbo.webhook_deliveries WHERE organization_id = N'org_a';"));
        await CronusFlowSqlServerTenantContext.SetAsync(
            tenant,
            CronusFlowSqlServerTenantScope.FromVerifiedJob("org_b", "job_1", "principal_b"));
        Assert.Equal(0, await ScalarIntAsync(tenant, "SELECT COUNT(*) FROM dbo.webhook_subscriptions;"));
        Assert.Equal(0, await ScalarIntAsync(tenant, "SELECT COUNT(*) FROM dbo.webhook_deliveries;"));
    }

    private static Func<string, string?> Enabled(string module) =>
        variable => variable == CronusFlowHostedModuleFlags.VariableName(module) ? "true" : null;

    private static Task SetOwnerContextAsync(SqlConnection connection, string organizationId) =>
        CronusFlowSqlServerTenantContext.SetAsync(
            connection,
            CronusFlowSqlServerTenantScope.FromVerifiedJob(organizationId, "test-seed"));

    private static async Task SeedDuplicateRowAsync(
        SqlConnection connection,
        string organizationId,
        string eventKey,
        string eventType)
    {
        await SetOwnerContextAsync(connection, organizationId);
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.business_event_duplicates
                (organization_id, event_key, event_type, duplicate_count, first_duplicate_at, last_duplicate_at)
            VALUES (@organization_id, @event_key, @event_type, 1, @timestamp, @timestamp);
            """,
            ("@organization_id", organizationId),
            ("@event_key", eventKey),
            ("@event_type", eventType),
            ("@timestamp", Timestamp));
    }

    private static Task<CronusFlowSchemaInitializationResult> InitializeModuleAsync(
        string module,
        CronusFlowSqlServerOptions options,
        CancellationToken cancellationToken) => module switch
        {
            "platform" => CronusFlow.Platform.Data.SqlServer.PlatformSqlServerModuleDatabase.InitializeAsync(options, cancellationToken),
            "workforce" => CronusFlow.Workforce.Data.SqlServer.WorkforceSqlServerModuleDatabase.InitializeAsync(options, cancellationToken),
            "operations" => CronusFlow.Operations.Data.SqlServer.OperationsSqlServerModuleDatabase.InitializeAsync(options, cancellationToken),
            "calendar" => CronusFlow.Calendar.Data.SqlServer.CalendarSqlServerModuleDatabase.InitializeAsync(options, cancellationToken),
            "email" => CronusFlow.Email.Data.SqlServer.EmailSqlServerModuleDatabase.InitializeAsync(options, cancellationToken),
            "databases" => CronusFlow.Databases.Data.SqlServer.DatabasesSqlServerModuleDatabase.InitializeAsync(options, cancellationToken),
            "reporting" => CronusFlow.Reporting.Data.SqlServer.ReportingSqlServerModuleDatabase.InitializeAsync(options, cancellationToken),
            "webhooks" => CronusFlow.Webhooks.Data.SqlServer.WebhooksSqlServerModuleDatabase.InitializeAsync(options, cancellationToken),
            _ => throw new InvalidOperationException("Unknown module."),
        };

    private static Task<CronusFlowSchemaValidation> ValidateModuleAsync(
        string module,
        CronusFlowSqlServerOptions options,
        CancellationToken cancellationToken) => module switch
        {
            "platform" => CronusFlow.Platform.Data.SqlServer.PlatformSqlServerModuleDatabase.ValidateCurrentSchemaAsync(options, cancellationToken),
            "workforce" => CronusFlow.Workforce.Data.SqlServer.WorkforceSqlServerModuleDatabase.ValidateCurrentSchemaAsync(options, cancellationToken),
            "operations" => CronusFlow.Operations.Data.SqlServer.OperationsSqlServerModuleDatabase.ValidateCurrentSchemaAsync(options, cancellationToken),
            "calendar" => CronusFlow.Calendar.Data.SqlServer.CalendarSqlServerModuleDatabase.ValidateCurrentSchemaAsync(options, cancellationToken),
            "email" => CronusFlow.Email.Data.SqlServer.EmailSqlServerModuleDatabase.ValidateCurrentSchemaAsync(options, cancellationToken),
            "databases" => CronusFlow.Databases.Data.SqlServer.DatabasesSqlServerModuleDatabase.ValidateCurrentSchemaAsync(options, cancellationToken),
            "reporting" => CronusFlow.Reporting.Data.SqlServer.ReportingSqlServerModuleDatabase.ValidateCurrentSchemaAsync(options, cancellationToken),
            "webhooks" => CronusFlow.Webhooks.Data.SqlServer.WebhooksSqlServerModuleDatabase.ValidateCurrentSchemaAsync(options, cancellationToken),
            _ => throw new InvalidOperationException("Unknown module."),
        };

    private static async Task<int> ExecuteAsync(
        SqlConnection connection,
        string sql,
        params (string Name, object? Value)[] parameters) =>
        await ExecuteAsync(connection, sql, null, parameters);

    private static async Task<int> ExecuteAsync(
        SqlConnection connection,
        string sql,
        SqlTransaction? transaction,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return await command.ExecuteNonQueryAsync();
    }

    private static async Task<int> ScalarIntAsync(
        SqlConnection connection,
        string sql,
        params (string Name, object? Value)[] parameters) =>
        await ScalarIntAsync(connection, sql, null, parameters);

    private static async Task<int> ScalarIntAsync(
        SqlConnection connection,
        string sql,
        SqlTransaction? transaction,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        var result = await command.ExecuteScalarAsync();
        return Convert.ToInt32(result, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<string?> ScalarStringAsync(
        SqlConnection connection,
        string sql,
        SqlTransaction? transaction = null)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull
            ? null
            : Convert.ToString(result, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<(string? First, string? Second)> ScalarStringPairAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        string sql)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (
            reader.IsDBNull(0) ? null : reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetString(1));
    }
}

internal sealed class Phase3SqlServerFactAttribute : FactAttribute
{
    public Phase3SqlServerFactAttribute()
    {
        if (Phase3SqlServerTestSettings.TryCreate() is null)
        {
            Skip = "Set CRONUSFLOW_TEST_SQLSERVER_HOST, _USERNAME and _PASSWORD (and optional _PORT, _DATABASE) to run the Phase 3 SQL Server checks.";
        }
    }
}

internal sealed class Phase3SqlServerTheoryAttribute : TheoryAttribute
{
    public Phase3SqlServerTheoryAttribute()
    {
        if (Phase3SqlServerTestSettings.TryCreate() is null)
        {
            Skip = "Set CRONUSFLOW_TEST_SQLSERVER_HOST, _USERNAME and _PASSWORD (and optional _PORT, _DATABASE) to run the Phase 3 SQL Server checks.";
        }
    }
}

internal sealed record Phase3SqlServerTestSettings(
    string Host,
    int Port,
    string Username,
    string Password,
    string DatabasePrefix)
{
    public const string Prefix = "CRONUSFLOW_TEST_SQLSERVER";

    public static Phase3SqlServerTestSettings? TryCreate()
    {
        var host = Environment.GetEnvironmentVariable(Prefix + "_HOST");
        var username = Environment.GetEnvironmentVariable(Prefix + "_USERNAME");
        var password = Environment.GetEnvironmentVariable(Prefix + "_PASSWORD");
        if (string.IsNullOrWhiteSpace(host)
            || string.IsNullOrWhiteSpace(username)
            || string.IsNullOrEmpty(password))
        {
            return null;
        }

        var portText = Environment.GetEnvironmentVariable(Prefix + "_PORT");
        var port = 1433;
        if (!string.IsNullOrWhiteSpace(portText)
            && (!int.TryParse(portText, out port) || port is < 1 or > 65535))
        {
            return null;
        }

        var database = Environment.GetEnvironmentVariable(Prefix + "_DATABASE");
        var databasePrefix = string.IsNullOrWhiteSpace(database)
            ? "CronusFlowPhase3Test"
            : database.Trim();
        if (databasePrefix.Length > 80 || databasePrefix.Any(char.IsControl))
        {
            return null;
        }

        return new Phase3SqlServerTestSettings(host.Trim(), port, username.Trim(), password, databasePrefix);
    }
}

internal sealed record Phase3RoleLogin(string Username, string Password);

internal sealed class Phase3SqlServerTestScope : IAsyncDisposable
{
    private readonly Phase3SqlServerTestSettings _settings;
    private readonly List<string> _logins = [];
    private bool _disposed;

    private Phase3SqlServerTestScope(Phase3SqlServerTestSettings settings, string database)
    {
        _settings = settings;
        Database = database;
        OwnerOptions = OptionsFor(settings, database, settings.Username, settings.Password, false, 100, "phase3-owner");
    }

    public string Database { get; }

    public CronusFlowSqlServerOptions OwnerOptions { get; }

    public static async Task<Phase3SqlServerTestScope> CreateAsync()
    {
        var settings = Phase3SqlServerTestSettings.TryCreate()
            ?? throw new InvalidOperationException("SQL Server test settings are not configured.");
        var suffix = "_" + Guid.NewGuid().ToString("N");
        var maxPrefix = Math.Max(1, 80 - suffix.Length);
        var database = settings.DatabasePrefix[..Math.Min(settings.DatabasePrefix.Length, maxPrefix)] + suffix;
        await using var connection = new SqlConnection(
            OptionsFor(settings, database, settings.Username, settings.Password, false, 100, "phase3-master")
                .CreateConnectionString("master"));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"CREATE DATABASE [{database}];";
        await command.ExecuteNonQueryAsync();
        return new Phase3SqlServerTestScope(settings, database);
    }

    public async Task<SqlConnection> OpenOwnerAsync()
    {
        var connection = new SqlConnection(OwnerOptions.CreateConnectionString());
        await connection.OpenAsync();
        return connection;
    }

    public CronusFlowSqlServerOptions OptionsForLogin(
        Phase3RoleLogin login,
        int maxPoolSize = 100,
        string applicationName = "phase3-role") =>
        OptionsFor(_settings, Database, login.Username, login.Password, true, maxPoolSize, applicationName);

    public async Task<Phase3RoleLogin> CreateRoleLoginAsync(string roleName)
    {
        var login = $"sfp3_{Guid.NewGuid():N}";
        var password = $"CronusFlow_P3!{Guid.NewGuid():N}aa";
        await using (var master = new SqlConnection(
            OptionsFor(_settings, "master", _settings.Username, _settings.Password, false, 100, "phase3-master")
                .CreateConnectionString("master")))
        {
            await master.OpenAsync();
            await using var command = master.CreateCommand();
            command.CommandText =
                $"CREATE LOGIN [{login}] WITH PASSWORD = N'{password}', CHECK_POLICY = OFF, CHECK_EXPIRATION = OFF;";
            await command.ExecuteNonQueryAsync();
        }

        _logins.Add(login);
        await using (var database = await OpenOwnerAsync())
        {
            await using var command = database.CreateCommand();
            command.CommandText =
                $"""
                CREATE USER [{login}] FOR LOGIN [{login}];
                ALTER ROLE [{roleName}] ADD MEMBER [{login}];
                """;
            await command.ExecuteNonQueryAsync();
        }

        return new Phase3RoleLogin(login, password);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        SqlConnection.ClearAllPools();
        try
        {
            await using var connection = new SqlConnection(
                OptionsFor(_settings, "master", _settings.Username, _settings.Password, false, 100, "phase3-master")
                    .CreateConnectionString("master"));
            await connection.OpenAsync();
            await using (var command = connection.CreateCommand())
            {
                command.CommandText =
                    $"""
                    IF DB_ID(N'{Database}') IS NOT NULL
                    BEGIN
                        ALTER DATABASE [{Database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                        DROP DATABASE [{Database}];
                    END
                    """;
                await command.ExecuteNonQueryAsync();
            }

            foreach (var login in _logins)
            {
                await using var dropLogin = connection.CreateCommand();
                dropLogin.CommandText =
                    $"IF SUSER_ID(N'{login}') IS NOT NULL DROP LOGIN [{login}];";
                await dropLogin.ExecuteNonQueryAsync();
            }
        }
        catch (SqlException)
        {
        }
    }

    private static CronusFlowSqlServerOptions OptionsFor(
        Phase3SqlServerTestSettings settings,
        string database,
        string username,
        string password,
        bool pooling,
        int maxPoolSize,
        string applicationName) =>
        new(
            settings.Host,
            settings.Port,
            database,
            username,
            password,
            encrypt: true,
            trustServerCertificate: true,
            pooling: pooling,
            maxPoolSize: maxPoolSize,
            applicationName: applicationName);
}

