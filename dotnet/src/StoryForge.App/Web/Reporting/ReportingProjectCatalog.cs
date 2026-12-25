using StoryForge.Reporting;

namespace StoryForge.App.Web.Reporting;

/// <summary>Allowlisted project and artifact reporting catalog metadata.</summary>
internal static class ReportingProjectCatalog
{
    public const string MetadataProviderId = "project.metadata";
    public const string ArtifactProviderId = "project.artifact";
    public const string DeliverableProviderId = "project.deliverable";

    public static ReportDatasetDescriptor Metadata { get; } = new(
        MetadataProviderId,
        "Project metadata",
        "Safe project summary fields without settings, paths, ownership or secrets.",
        [
            Text("project_id", "Project ID", 160),
            Text("name", "Name", 200),
            Text("description", "Description", 2000),
            Text("status", "Status", 40),
            DateTime("created_at", "Created at"),
            DateTime("updated_at", "Updated at"),
        ],
        ReportingLimits.DefaultRowLimit,
        ReportingLimits.MaxRowsPerTable);

    public static ReportDatasetDescriptor Artifact { get; } = new(
        ArtifactProviderId,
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
            DateTime("created_at", "Created at"),
            Content("content"),
        ],
        ReportingLimits.DefaultRowLimit,
        ReportingLimits.MaxRowsPerTable);

    public static ReportDatasetDescriptor Deliverable { get; } = new(
        DeliverableProviderId,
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
            DateTime("created_at", "Created at"),
            Content("content"),
        ],
        ReportingLimits.DefaultRowLimit,
        ReportingLimits.MaxRowsPerTable);

    private static ReportFieldDescriptor Text(
        string name,
        string label,
        int maxLength) =>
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

    private static ReportFieldDescriptor DateTime(string name, string label) =>
        new(
            name,
            label,
            ReportValueTypes.DateTime,
            ReportSensitivities.Internal,
            Reportable: true);
}
