namespace StoryForge.Reporting;

public sealed record ReportScope(string Kind);

public sealed record ReportParameterDefinition(
    string Key,
    string Type,
    bool Required = false,
    string? DefaultValue = null,
    IReadOnlyList<string>? AllowedValues = null);

public sealed record ReportBinding(
    string Id,
    string Provider,
    IReadOnlyDictionary<string, string?> Parameters);

public sealed record ReportTemplateReference(string TemplateKey, int Version);

public sealed record ReportSectionDefinition(
    string Kind,
    string? Text = null,
    string? Title = null,
    string? BindingId = null,
    IReadOnlyList<string>? Columns = null,
    IReadOnlyList<string>? Metrics = null,
    string? Asset = null,
    string? AltText = null,
    string? ChartKind = null);

public sealed record ReportDefinition(
    string SchemaVersion,
    string OrganizationId,
    string ReportKey,
    int Version,
    string Status,
    string Title,
    ReportScope Scope,
    IReadOnlyList<string> Formats,
    IReadOnlyList<ReportParameterDefinition> Parameters,
    IReadOnlyList<ReportBinding> Bindings,
    IReadOnlyList<ReportSectionDefinition> Sections,
    ReportTemplateReference Template,
    string FieldPolicy = ReportFieldPolicies.ProviderDefault,
    string Sensitivity = ReportSensitivities.Internal,
    string ReviewPolicy = ReportReviewPolicies.None);
