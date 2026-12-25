using StoryForge.Reporting;

namespace StoryForge.App.Web.Reporting;

/// <summary>
/// Allowlisted Operations report catalog. Fields are the existing Phase 7
/// projections with personal/contact/assignee columns and raw event payloads
/// removed for the first-slice defaults.
/// </summary>
internal static class ReportingOperationsCatalog
{
    public const string SummaryProviderId = "operations.summary";

    public static readonly IReadOnlyList<string> DatasetKeys =
        ["operations", "work_items", "commitments", "reservations", "resources", "events"];

    public static ReportDatasetDescriptor Summary { get; } = Descriptor(
        SummaryProviderId,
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
        ]);

    public static ReportDatasetDescriptor Dataset(string key) => key switch
    {
        "operations" => Descriptor(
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
                DateTime("created_at", "Created at"),
                DateTime("updated_at", "Updated at"),
                DateTime("closed_at", "Closed at"),
            ]),
        "work_items" => Descriptor(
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
                DateTime("due_at", "Due at"),
                DateTime("created_at", "Created at"),
                DateTime("updated_at", "Updated at"),
                DateTime("completed_at", "Completed at"),
                DateTime("cancelled_at", "Cancelled at"),
            ]),
        "commitments" => Descriptor(
            "operations.commitments",
            "Commitments",
            "Allowlisted commitment rows and service windows.",
            [
                Text("commitment_id", "Commitment ID", 160),
                Text("operation_id", "Operation ID", 160),
                Text("kind", "Kind", 80),
                Text("state", "State", 40),
                DateTime("due_at", "Due at"),
                DateTime("service_window_start", "Service window start"),
                DateTime("service_window_end", "Service window end"),
                Text("time_zone", "Time zone", 64),
                DateTime("created_at", "Created at"),
                DateTime("updated_at", "Updated at"),
            ]),
        "reservations" => Descriptor(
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
                DateTime("start_at", "Start at"),
                DateTime("end_at", "End at"),
                Text("status", "Status", 40),
                DateTime("created_at", "Created at"),
                DateTime("updated_at", "Updated at"),
            ]),
        "resources" => Descriptor(
            "operations.resources",
            "Resources",
            "Allowlisted resource rows without contact or reference details.",
            [
                Text("resource_id", "Resource ID", 160),
                Text("resource_type_id", "Resource type ID", 160),
                Text("status", "Status", 40),
                Text("time_zone", "Time zone", 64),
                Integer("capacity", "Capacity"),
                DateTime("created_at", "Created at"),
                DateTime("updated_at", "Updated at"),
            ]),
        _ => Descriptor(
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
                DateTime("occurred_at", "Occurred at"),
            ]),
    };

    private static ReportDatasetDescriptor Descriptor(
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

    private static ReportFieldDescriptor Integer(string name, string label) =>
        new(
            name,
            label,
            ReportValueTypes.Integer,
            ReportSensitivities.Internal,
            Reportable: true);

    private static ReportFieldDescriptor DateTime(string name, string label) =>
        new(
            name,
            label,
            ReportValueTypes.DateTime,
            ReportSensitivities.Internal,
            Reportable: true);
}
