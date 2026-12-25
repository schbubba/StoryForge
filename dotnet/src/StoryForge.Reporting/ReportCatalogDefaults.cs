namespace StoryForge.Reporting;

/// <summary>Approved first-slice provider descriptor metadata for publication validation.</summary>
public static class ReportCatalogDefaults
{
    public static ReportCatalog Create()
    {
        static ReportFieldDescriptor Field(
            string name,
            string label,
            string type,
            string sensitivity = ReportSensitivities.Internal,
            int? maxLength = null) =>
            new(name, label, type, sensitivity, Reportable: true, MaxLength: maxLength);

        static ReportFieldDescriptor Text(string name, string label, int max = 512) =>
            Field(name, label, ReportValueTypes.Text, maxLength: max);

        static ReportFieldDescriptor DateTimeField(string name, string label) =>
            Field(name, label, ReportValueTypes.DateTime);

        static ReportFieldDescriptor Integer(string name, string label) =>
            Field(name, label, ReportValueTypes.Integer);

        static ReportDatasetDescriptor Dataset(
            string id,
            string label,
            string description,
            IReadOnlyList<ReportFieldDescriptor> fields) =>
            new(id, label, description, fields, ReportingLimits.DefaultRowLimit, ReportingLimits.MaxRowsPerTable);

        return new ReportCatalog(
            [
                Dataset(
                    "operations.summary",
                    "Operations summary",
                    "Allowlisted operations summary metrics with an explicit asOf.",
                    [
                        Integer("open_work_items", "Open work items"),
                        Integer("overdue_work_items", "Overdue work items"),
                        Integer("due_today", "Due today"),
                        Integer("at_risk_commitments", "At-risk commitments"),
                        Integer("breached_commitments", "Breached commitments"),
                        Integer("waiting_decisions", "Waiting decisions"),
                        Integer("failed_rule_runs", "Failed rule runs"),
                        Integer("failed_integration_actions", "Failed integration actions"),
                        Integer("reservation_conflicts", "Reservation conflicts"),
                        Integer("unclaimed_queue_work", "Unclaimed queue work"),
                        Integer("failed_linked_runs", "Failed linked runs"),
                        Text("queue_id", "Queue id", 128),
                        Text("queue_name", "Queue name", 200),
                        Integer("queue_open_work_items", "Queue open work items"),
                        Integer("queue_overdue_work_items", "Queue overdue work items"),
                        Integer("queue_waiting_decisions", "Queue waiting decisions"),
                    ]),
                Dataset(
                    "operations.operations",
                    "Operations",
                    "Allowlisted Operations dataset.",
                    [
                        Text("operation_id", "Operation id", 128),
                        Text("operation_type_key", "Operation type", 128),
                        Text("operation_type_version", "Operation type version", 64),
                        Text("state", "State", 64),
                        Text("priority", "Priority", 64),
                        Text("outcome_code", "Outcome code", 64),
                        DateTimeField("created_at", "Created at"),
                        DateTimeField("updated_at", "Updated at"),
                        DateTimeField("closed_at", "Closed at"),
                    ]),
                Dataset(
                    "operations.work_items",
                    "Work items",
                    "Allowlisted Operations work-item fields without assignee or contact fields.",
                    [
                        Text("work_item_id", "Work item id", 128),
                        Text("operation_id", "Operation id", 128),
                        Text("queue_id", "Queue id", 128),
                        Text("kind", "Kind", 64),
                        Text("status", "Status", 64),
                        Text("priority", "Priority", 64),
                        DateTimeField("due_at", "Due at"),
                        DateTimeField("created_at", "Created at"),
                        DateTimeField("updated_at", "Updated at"),
                        DateTimeField("completed_at", "Completed at"),
                        DateTimeField("cancelled_at", "Cancelled at"),
                    ]),
                Dataset(
                    "operations.commitments",
                    "Commitments",
                    "Allowlisted Operations commitment fields.",
                    [
                        Text("commitment_id", "Commitment id", 128),
                        Text("operation_id", "Operation id", 128),
                        Text("kind", "Kind", 64),
                        Text("state", "State", 64),
                        DateTimeField("due_at", "Due at"),
                        DateTimeField("service_window_start", "Service window start"),
                        DateTimeField("service_window_end", "Service window end"),
                        Text("time_zone", "Time zone", 64),
                        DateTimeField("created_at", "Created at"),
                        DateTimeField("updated_at", "Updated at"),
                    ]),
                Dataset(
                    "operations.reservations",
                    "Reservations",
                    "Allowlisted Operations reservation fields.",
                    [
                        Text("reservation_set_id", "Reservation set id", 128),
                        Text("reservation_id", "Reservation id", 128),
                        Text("resource_id", "Resource id", 128),
                        Text("resource_type_id", "Resource type id", 128),
                        Text("operation_id", "Operation id", 128),
                        Text("commitment_id", "Commitment id", 128),
                        Field("quantity", "Quantity", ReportValueTypes.Number),
                        DateTimeField("start_at", "Start at"),
                        DateTimeField("end_at", "End at"),
                        Text("status", "Status", 64),
                        DateTimeField("created_at", "Created at"),
                        DateTimeField("updated_at", "Updated at"),
                    ]),
                Dataset(
                    "operations.resources",
                    "Resources",
                    "Allowlisted Operations resource fields.",
                    [
                        Text("resource_id", "Resource id", 128),
                        Text("resource_type_id", "Resource type id", 128),
                        Text("status", "Status", 64),
                        Text("time_zone", "Time zone", 64),
                        Field("capacity", "Capacity", ReportValueTypes.Number),
                        DateTimeField("created_at", "Created at"),
                        DateTimeField("updated_at", "Updated at"),
                    ]),
                Dataset(
                    "operations.events",
                    "Events",
                    "Allowlisted Operations event metadata without raw payloads.",
                    [
                        Integer("sequence", "Sequence"),
                        Text("event_id", "Event id", 128),
                        Text("event_type", "Event type", 128),
                        Text("subject_type", "Subject type", 64),
                        Text("subject_id", "Subject id", 128),
                        Text("source", "Source", 128),
                        Text("correlation_id", "Correlation id", 128),
                        DateTimeField("occurred_at", "Occurred at"),
                    ]),
                Dataset(
                    "project.metadata",
                    "Project metadata",
                    "Safe project fields without secrets or full settings.",
                    [
                        Text("project_id", "Project id", 128),
                        Text("name", "Name", 200),
                        Text("description", "Description", 4000),
                        Text("status", "Status", 64),
                        DateTimeField("created_at", "Created at"),
                        DateTimeField("updated_at", "Updated at"),
                    ]),
                Dataset(
                    "project.artifact",
                    "Project artifact",
                    "Approved project artifact metadata without stored paths or unapproved bytes.",
                    [
                        Text("artifact_id", "Artifact id", 128),
                        Integer("version", "Version"),
                        Text("artifact_type", "Artifact type", 64),
                        Text("status", "Status", 64),
                        Text("media_type", "Media type", 200),
                        Field("byte_length", "Byte length", ReportValueTypes.Integer),
                        Text("content_hash", "Content hash", 128),
                        Text("producer_kind", "Producer kind", 64),
                        DateTimeField("created_at", "Created at"),
                    ]),
                Dataset(
                    "project.deliverable",
                    "Project deliverable",
                    "Declared workflow outputs matched to their latest artifact versions.",
                    [
                        Text("output_name", "Output name", 128),
                        Text("workflow_id", "Workflow id", 128),
                        Text("workflow_version", "Workflow version", 64),
                        Text("artifact_id", "Artifact id", 128),
                        Integer("version", "Version"),
                        Text("run_id", "Run id", 128),
                        Text("media_type", "Media type", 200),
                        Text("status", "Status", 64),
                        DateTimeField("created_at", "Created at"),
                    ]),
            ],
            new HashSet<string>(ReportBlockKinds.All, StringComparer.Ordinal),
            ReportLimits.Default);
    }
}

/// <summary>First-slice renderer capability declarations used before adapter publication.</summary>
public static class ReportRendererDefaults
{
    public static IReadOnlyList<ReportRendererCapabilities> Create() =>
    [
        new ReportRendererCapabilities(
            "xlsx.closedxml",
            "1.0.0",
            ReportFormats.Xlsx,
            new HashSet<string>(ReportBlockKinds.All, StringComparer.Ordinal)),
        new ReportRendererCapabilities(
            "docx.openxml",
            "1.0.0",
            ReportFormats.Docx,
            new HashSet<string>(ReportBlockKinds.All, StringComparer.Ordinal)),
        new ReportRendererCapabilities(
            "pdf.playwright",
            "1.0.0",
            ReportFormats.Pdf,
            new HashSet<string>(ReportBlockKinds.All, StringComparer.Ordinal)),
    ];
}
