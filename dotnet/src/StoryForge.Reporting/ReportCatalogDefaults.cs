using StoryForge.Reporting.Renderers;

namespace StoryForge.Reporting;

/// <summary>
/// Approved first-slice provider descriptor metadata. Data providers and
/// publication validation share this catalog so definitions validate against
/// the exact fields that runtime providers expose.
/// </summary>
public static class ReportCatalogDefaults
{
    public static ReportCatalog Create() =>
        new(
            CreateDatasets(),
            new HashSet<string>(ReportBlockKinds.All, StringComparer.Ordinal),
            ReportLimits.Default);

    public static IReadOnlyList<ReportDatasetDescriptor> CreateDatasets() =>
    [
        Dataset(
            "operations.summary",
            "Operations summary",
            "Current-state operations counts, aging buckets and queue summaries at an explicit asOf.",
            [
                Text("group", "Group", 40),
                Text("key", "Key", 160),
                Text("label", "Label", 200),
                Integer("primary_value", "Primary value"),
                Integer("secondary_value", "Secondary value"),
                Integer("tertiary_value", "Tertiary value"),
                Text("time_zone", "Time zone", 64),
            ]),
        Dataset(
            "operations.operations",
            "Operations",
            "Allowlisted operations rows for the owning organization.",
            [
                Text("operation_id", "Operation ID", 160),
                Text("operation_type_key", "Operation type", 100),
                Integer("operation_type_version", "Operation type version"),
                Text("state", "State", 40),
                Text("priority", "Priority", 40),
                Text("outcome_code", "Outcome", 80),
                DateTimeField("created_at", "Created at"),
                DateTimeField("updated_at", "Updated at"),
                DateTimeField("closed_at", "Closed at"),
            ]),
        Dataset(
            "operations.work_items",
            "Work items",
            "Allowlisted work items without personal, contact or assignee columns.",
            [
                Text("work_item_id", "Work item ID", 160),
                Text("operation_id", "Operation ID", 160),
                Text("queue_id", "Queue ID", 160),
                Text("kind", "Kind", 80),
                Text("status", "Status", 40),
                Text("priority", "Priority", 40),
                DateTimeField("due_at", "Due at"),
                DateTimeField("created_at", "Created at"),
                DateTimeField("updated_at", "Updated at"),
                DateTimeField("completed_at", "Completed at"),
                DateTimeField("cancelled_at", "Cancelled at"),
            ]),
        Dataset(
            "operations.commitments",
            "Commitments",
            "Allowlisted commitment rows and service windows.",
            [
                Text("commitment_id", "Commitment ID", 160),
                Text("operation_id", "Operation ID", 160),
                Text("kind", "Kind", 80),
                Text("state", "State", 40),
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
            "Allowlisted resource reservation rows.",
            [
                Text("reservation_set_id", "Reservation set ID", 160),
                Text("reservation_id", "Reservation ID", 160),
                Text("resource_id", "Resource ID", 160),
                Text("resource_type_id", "Resource type ID", 160),
                Text("operation_id", "Operation ID", 160),
                Text("commitment_id", "Commitment ID", 160),
                Integer("quantity", "Quantity"),
                DateTimeField("start_at", "Start at"),
                DateTimeField("end_at", "End at"),
                Text("status", "Status", 40),
                DateTimeField("created_at", "Created at"),
                DateTimeField("updated_at", "Updated at"),
            ]),
        Dataset(
            "operations.resources",
            "Resources",
            "Allowlisted resource rows without contact or reference details.",
            [
                Text("resource_id", "Resource ID", 160),
                Text("resource_type_id", "Resource type ID", 160),
                Text("status", "Status", 40),
                Text("time_zone", "Time zone", 64),
                Integer("capacity", "Capacity"),
                DateTimeField("created_at", "Created at"),
                DateTimeField("updated_at", "Updated at"),
            ]),
        Dataset(
            "operations.events",
            "Events",
            "Allowlisted event metadata without raw event payloads.",
            [
                Integer("sequence", "Sequence"),
                Text("event_id", "Event ID", 160),
                Text("event_type", "Event type", 120),
                Text("subject_type", "Subject type", 80),
                Text("subject_id", "Subject ID", 160),
                Text("source", "Source", 100),
                Text("correlation_id", "Correlation ID", 160),
                DateTimeField("occurred_at", "Occurred at"),
            ]),
        Dataset(
            "project.metadata",
            "Project metadata",
            "Safe project summary fields without settings, paths, ownership or secrets.",
            [
                Text("project_id", "Project ID", 160),
                Text("name", "Name", 200),
                Text("description", "Description", 2000),
                Text("status", "Status", 40),
                DateTimeField("created_at", "Created at"),
                DateTimeField("updated_at", "Updated at"),
            ]),
        Dataset(
            "project.artifact",
            "Project artifact",
            "One validated project artifact version with approved metadata and optional text content.",
            [
                Text("artifact_id", "Artifact ID", 200),
                Integer("version", "Version"),
                Text("artifact_type", "Artifact type", 80),
                Text("status", "Status", 40),
                Text("media_type", "Media type", 200),
                Integer("byte_length", "Byte length"),
                Text("content_hash", "Content hash", 64),
                Text("run_id", "Run ID", 160),
                Text("step_id", "Step ID", 160),
                Integer("attempt", "Attempt"),
                Text("file_name", "File name", 200),
                DateTimeField("created_at", "Created at"),
                Content("content"),
            ]),
        Dataset(
            "project.deliverable",
            "Project deliverable",
            "One declared workflow output resolved to its latest validated project artifact version.",
            [
                Text("workflow_id", "Workflow ID", 160),
                Text("workflow_version", "Workflow version", 64),
                Text("output_name", "Output name", 160),
                Text("model", "Model", 200),
                Text("from", "Source", 160),
                Text("artifact_id", "Artifact ID", 200),
                Integer("artifact_version", "Artifact version"),
                Text("artifact_type", "Artifact type", 80),
                Text("status", "Status", 40),
                Text("media_type", "Media type", 200),
                Integer("byte_length", "Byte length"),
                Text("content_hash", "Content hash", 64),
                Text("run_id", "Run ID", 160),
                Text("step_id", "Step ID", 160),
                Integer("attempt", "Attempt"),
                DateTimeField("created_at", "Created at"),
                Content("content"),
            ]),
    ];

    private static ReportDatasetDescriptor Dataset(
        string id,
        string label,
        string description,
        IReadOnlyList<ReportFieldDescriptor> fields) =>
        new(
            id,
            label,
            description,
            fields,
            ReportingLimits.DefaultRowLimit,
            ReportingLimits.MaxRowsPerTable);

    private static ReportFieldDescriptor Text(
        string name,
        string label,
        int maxLength = ReportingLimits.MaxTextLength) =>
        new(
            name,
            label,
            ReportValueTypes.Text,
            ReportSensitivities.Internal,
            Reportable: true,
            MaxLength: maxLength);

    private static ReportFieldDescriptor Content(string name) =>
        new(
            name,
            "Content",
            ReportValueTypes.Text,
            ReportSensitivities.Confidential,
            Reportable: true,
            MaxLength: ReportingLimits.MaxTextLength);

    private static ReportFieldDescriptor Integer(string name, string label) =>
        new(
            name,
            label,
            ReportValueTypes.Integer,
            ReportSensitivities.Internal,
            Reportable: true);

    private static ReportFieldDescriptor DateTimeField(string name, string label) =>
        new(
            name,
            label,
            ReportValueTypes.DateTime,
            ReportSensitivities.Internal,
            Reportable: true);
}

/// <summary>First-slice renderer capability declarations used before adapter publication.</summary>
public static class ReportRendererDefaults
{
    public static IReadOnlyList<ReportRendererCapabilities> Create() =>
    [
        new ReportRendererCapabilities(
            XlsxReportRenderer.Id,
            XlsxReportRenderer.Version,
            ReportFormats.Xlsx,
            new HashSet<string>(ReportBlockKinds.All, StringComparer.Ordinal)),
        new ReportRendererCapabilities(
            DocxReportRenderer.Id,
            DocxReportRenderer.Version,
            ReportFormats.Docx,
            new HashSet<string>(ReportBlockKinds.All, StringComparer.Ordinal)),
        new ReportRendererCapabilities(
            PdfReportRenderer.Id,
            PdfReportRenderer.Version,
            ReportFormats.Pdf,
            new HashSet<string>(ReportBlockKinds.All, StringComparer.Ordinal)),
    ];
}
