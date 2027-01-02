namespace CronusFlow.HostedData.Providers;

/// <summary>
/// Explicit tenant-table allowlists per module. A hosted module export never
/// discovers tables blindly from a shared database; only tables listed for the
/// named module are considered, and runtime/secret tables remain filtered by
/// <see cref="HostedProviderSql.IsExcludedTableName"/>.
/// </summary>
public static class HostedModuleTableAllowlists
{
    public static readonly IReadOnlyCollection<string> Workforce =
    [
        "agent_assignments",
        "agent_capabilities",
        "agent_definitions",
        "agent_lifecycle_events",
        "agent_service_bindings",
        "human_members",
        "job_definition_duties",
        "job_definition_versions",
        "job_definitions",
        "member_contact_points",
        "member_engagements",
        "member_reporting_lines",
        "position_assignments",
        "position_reporting_relationships",
        "position_responsibilities",
        "positions",
        "workforce_agents",
        "workforce_bridge_records",
        "workforce_bridge_runs",
    ];

    public static readonly IReadOnlyCollection<string> Operations =
    [
        "automation_identity_designations",
        "business_event_duplicates",
        "business_event_maintenance",
        "business_events",
        "calendars",
        "commitment_breaches",
        "commitment_risk_policies",
        "commitments",
        "integration_action_exceptions",
        "integration_action_outbox",
        "integration_connection_grants",
        "integration_connections",
        "integration_inbound_endpoints",
        "integration_inbound_receipts",
        "operation_links",
        "operation_run_inbox",
        "operation_run_states",
        "operation_timeline",
        "operation_type_versions",
        "operations",
        "operations_idempotency_keys",
        "operations_outbox",
        "operations_report_outbox",
        "operations_saved_views",
        "organization_time_zones",
        "parties",
        "queue_members",
        "queues",
        "record_index",
        "record_relations",
        "record_type_versions",
        "records",
        "reservation_sets",
        "reservations",
        "resource_types",
        "resources",
        "rule_event_cursors",
        "rule_run_actions",
        "rule_runs",
        "rule_versions",
        "rules",
        "team_members",
        "teams",
        "trigger_fires",
        "triggers",
        "work_item_decisions",
        "work_item_dependencies",
        "work_item_events",
        "work_items",
    ];

    public static readonly IReadOnlyCollection<string> Calendar =
    [
        "platform_calendars",
        "platform_connections",
        "platform_event_occurrences",
        "platform_event_participants",
        "platform_event_reminders",
        "platform_events",
        "platform_feeds",
        "platform_sync_bindings",
        "platform_sync_conflicts",
        "platform_sync_mappings",
        "platform_sync_outbox",
    ];

    public static readonly IReadOnlyCollection<string> Email =
    [
        "email_connection_grants",
        "email_connections",
        "email_draft_approvals",
        "email_draft_versions",
        "email_drafts",
        "email_idempotency",
        "email_inbound_bindings",
        "email_inbound_cursors",
        "email_inbound_receipts",
        "email_send_exceptions",
        "email_send_outbox",
        "email_trigger_jobs",
    ];

    public static readonly IReadOnlyCollection<string> Databases =
    [
        "database_connections",
        "database_idempotency_keys",
        "database_saved_queries",
        "database_saved_query_versions",
    ];

    public static readonly IReadOnlyCollection<string> Reporting =
    [
        "report_branding",
        "report_definition_versions",
        "report_definitions",
        "report_generation_audit_outbox",
        "report_generation_jobs",
        "report_generation_requests",
        "report_generation_triggers",
        "report_project_template_overrides",
        "report_snapshots",
        "report_source_references",
        "report_template_versions",
        "report_templates",
        "report_trigger_rejected_audit_outbox",
        "reporting_cleanup_state",
    ];

    public static readonly IReadOnlyCollection<string> Organization =
    [
        "approval_authorities",
        "organization_relationships",
        "organization_template_adoptions",
        "organization_template_versions",
        "organization_templates",
        "organization_unit_closure",
        "organization_unit_history",
        "organization_units",
        "organizational_role_assignments",
        "organizational_role_authorities",
        "organizational_role_responsibilities",
        "organizational_roles",
        "organizations",
        "responsibility_assignments",
        "responsibility_definitions",
        "template_instantiations",
        "template_job_definition_duties",
        "template_job_definitions",
        "template_policy_associations",
        "template_position_definitions",
        "template_position_responsibilities",
        "template_responsibility_definitions",
        "template_role_authorities",
        "template_role_definitions",
        "template_role_responsibilities",
        "template_schedule_expectations",
        "template_unit_definitions",
        "template_unit_responsibilities",
        "template_update_proposals",
        "template_workflow_associations",
        "template_workforce_requirements",
    ];

    public static readonly IReadOnlyCollection<string> Webhooks =
    [
        "webhook_deliveries",
        "webhook_delivery_exceptions",
        "webhook_event_cursors",
        "webhook_events",
        "webhook_idempotency_keys",
        "webhook_inbound_endpoints",
        "webhook_inbound_receipts",
        "webhook_inbound_triggers",
        "webhook_subscriptions",
    ];

    public static IReadOnlyCollection<string>? ForModule(string moduleName) =>
        moduleName.Trim().ToLowerInvariant() switch
        {
            "workforce" => Workforce,
            "operations" => Operations,
            "calendar" => Calendar,
            "email" => Email,
            "databases" => Databases,
            "reporting" => Reporting,
            "organization" => Organization,
            "webhooks" => Webhooks,
            _ => null,
        };
}
