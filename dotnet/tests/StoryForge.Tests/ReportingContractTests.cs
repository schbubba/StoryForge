using StoryForge.Reporting;

namespace StoryForge.Tests;

/// <summary>
/// Domain contract tests for R1: definitions, templates, datasets, canonical
/// document blocks, catalog metadata and renderer capabilities.
/// </summary>
public sealed class ReportingContractTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Definition_validation_rejects_invalid_identifiers_versions_and_unknown_blocks()
    {
        var catalog = Catalog();
        var definition = Definition();
        Assert.NotNull(ReportDefinitionValidator.Validate(definition, catalog));

        var badKey = Assert.Throws<ReportingValidationException>(() =>
            ReportDefinitionValidator.Validate(definition with { ReportKey = "has space" }, catalog));
        Assert.Equal("report.identifier.invalid", badKey.Code);

        var badVersion = Assert.Throws<ReportingValidationException>(() =>
            ReportDefinitionValidator.Validate(definition with { Version = 0 }, catalog));
        Assert.Equal("report.version.invalid", badVersion.Code);

        var badSchema = Assert.Throws<ReportingValidationException>(() =>
            ReportDefinitionValidator.Validate(definition with { SchemaVersion = "v9" }, catalog));
        Assert.Equal("report.version.invalid", badSchema.Code);

        var badTemplateVersion = Assert.Throws<ReportingValidationException>(() =>
            ReportDefinitionValidator.Validate(
                definition with { Template = new ReportTemplateReference("default-project", 0) },
                catalog));
        Assert.Equal("report.version.invalid", badTemplateVersion.Code);

        var unknownBlock = Assert.Throws<ReportingValidationException>(() =>
            ReportDefinitionValidator.Validate(
                definition with
                {
                    Sections =
                    [
                        new ReportSectionDefinition("raw_html", Text: "<script>alert(1)</script>"),
                    ],
                },
                catalog));
        Assert.Equal("report.block.unknown", unknownBlock.Code);

        var markup = Assert.Throws<ReportingValidationException>(() =>
            ReportDefinitionValidator.Validate(
                definition with
                {
                    Sections =
                    [
                        new ReportSectionDefinition(ReportBlockKinds.Heading, Text: "<b>Title</b>"),
                    ],
                },
                catalog));
        Assert.Equal("report.section.invalid", markup.Code);
    }

    [Fact]
    public void Template_validation_rejects_unsafe_fields()
    {
        var template = Template();
        Assert.NotNull(ReportTemplateValidator.Validate(template));

        Assert.Equal("report.template.unsafe-field", Assert.Throws<ReportingValidationException>(() =>
            ReportTemplateValidator.Validate(template with { HeaderText = "<script>alert(1)</script>" })).Code);
        Assert.Equal("report.template.unsafe-field", Assert.Throws<ReportingValidationException>(() =>
            ReportTemplateValidator.Validate(template with { FooterText = "<img src=x>" })).Code);
        Assert.Equal("report.template.unsafe-field", Assert.Throws<ReportingValidationException>(() =>
            ReportTemplateValidator.Validate(template with
            {
                Typography = template.Typography with
                {
                    FontFamilies = ["Arial; url(https://evil.example/x)"],
                },
            })).Code);
        Assert.Equal("report.template.unsafe-field", Assert.Throws<ReportingValidationException>(() =>
            ReportTemplateValidator.Validate(template with
            {
                Typography = template.Typography with
                {
                    Colors = new Dictionary<string, string>
                    {
                        ["primary"] = "red; background:url(https://evil.example/x)",
                    },
                },
            })).Code);
        Assert.Equal("report.template.unsafe-field", Assert.Throws<ReportingValidationException>(() =>
            ReportTemplateValidator.Validate(template with { LogoAssetId = "../secret" })).Code);
        Assert.Equal("report.block.unknown", Assert.Throws<ReportingValidationException>(() =>
            ReportTemplateValidator.Validate(template with { AllowedBlocks = ["raw_html"] })).Code);
    }

    [Fact]
    public void Renderer_capability_validation_rejects_unsupported_blocks_and_formats()
    {
        var definition = Definition() with
        {
            Formats = [ReportFormats.Xlsx],
            Sections =
            [
                new ReportSectionDefinition(ReportBlockKinds.Heading, Text: "Client status"),
                new ReportSectionDefinition(
                    ReportBlockKinds.Table,
                    Title: "Work items",
                    BindingId: "workItems",
                    Columns: ["account_name", "amount"]),
                new ReportSectionDefinition(
                    ReportBlockKinds.Chart,
                    Title: "Trend",
                    BindingId: "workItems",
                    Metrics: ["open"],
                    ChartKind: ReportChartKinds.Bar),
            ],
        };

        var noChart = new ReportRendererCapabilities(
            "xlsx.fake",
            "1.0.0",
            ReportFormats.Xlsx,
            new HashSet<string>(
                [ReportBlockKinds.Heading, ReportBlockKinds.Table],
                StringComparer.Ordinal));
        var unsupportedBlock = Assert.Throws<ReportingValidationException>(() =>
            ReportCompatibilityValidator.ValidateRenderer(definition, noChart));
        Assert.Equal("report.renderer.unsupported-block", unsupportedBlock.Code);
        Assert.Contains("chart", unsupportedBlock.Message, StringComparison.Ordinal);

        var wrongFormat = new ReportRendererCapabilities(
            "pdf.fake",
            "1.0.0",
            ReportFormats.Pdf,
            new HashSet<string>(ReportBlockKinds.All, StringComparer.Ordinal));
        var unsupportedFormat = Assert.Throws<ReportingValidationException>(() =>
            ReportCompatibilityValidator.ValidateRenderer(definition, wrongFormat));
        Assert.Equal("report.renderer.unsupported-format", unsupportedFormat.Code);

        var supported = new ReportRendererCapabilities(
            "xlsx.fake",
            "1.0.0",
            ReportFormats.Xlsx,
            new HashSet<string>(ReportBlockKinds.All, StringComparer.Ordinal));
        ReportCompatibilityValidator.ValidateRenderer(definition, supported);

        var result = new RenderResult(
            [1, 2, 3],
            ReportFormats.MediaType(ReportFormats.Xlsx)!,
            "client-status-report.xlsx",
            [],
            "sha256:test");
        ReportCompatibilityValidator.ValidateRenderResult(result, supported);
        Assert.Equal("report.renderer.invalid-result", Assert.Throws<ReportingValidationException>(() =>
            ReportCompatibilityValidator.ValidateRenderResult(
                result with { FileName = "../escape.xlsx" },
                supported)).Code);
        Assert.Equal("report.renderer.invalid-result", Assert.Throws<ReportingValidationException>(() =>
            ReportCompatibilityValidator.ValidateRenderResult(
                result with { MediaType = "application/pdf" },
                supported)).Code);
    }

    [Fact]
    public void Catalog_and_dataset_validation_cover_sensitivity_and_limits()
    {
        var catalog = Catalog();
        Assert.NotNull(ReportCatalogValidator.Validate(catalog));

        var definition = Definition();
        Assert.NotNull(ReportDefinitionValidator.Validate(definition, catalog));

        var confidentialColumn = Assert.Throws<ReportingValidationException>(() =>
            ReportDefinitionValidator.Validate(
                definition with
                {
                    Sections =
                    [
                        new ReportSectionDefinition(
                            ReportBlockKinds.Table,
                            Title: "Contacts",
                            BindingId: "workItems",
                            Columns: ["contact_email"]),
                    ],
                },
                catalog));
        Assert.Equal("report.field.not_allowed", confidentialColumn.Code);

        var restricted = new ReportFieldDescriptor(
            "secret_note",
            "Secret note",
            ReportValueTypes.Text,
            ReportSensitivities.Restricted,
            Reportable: true);
        var badCatalog = catalog with
        {
            Datasets =
            [
                catalog.Datasets[0] with { Fields = [restricted] },
            ],
        };
        var restrictedField = Assert.Throws<ReportingValidationException>(() =>
            ReportCatalogValidator.Validate(badCatalog));
        Assert.Equal("report.field.not_allowed", restrictedField.Code);

        var dataset = Dataset();
        ReportDatasetValidator.Validate(dataset);

        var tightLimits = new ReportLimits(DefaultRowLimit: 1, MaxRowsPerTable: 1);
        var tooManyRows = Assert.Throws<ReportingValidationException>(() =>
            ReportDatasetValidator.Validate(
                dataset with
                {
                    Rows =
                    [
                        .. dataset.Rows,
                        new ReportDatasetRow([new ReportValue(ReportValueTypes.Text, Text: "Beta")]),
                    ],
                    ReturnedRowCount = 2,
                    TotalRowCount = 2,
                },
                tightLimits));
        Assert.Equal("report.limit.exceeded", tooManyRows.Code);

        var mismatchedCell = Assert.Throws<ReportingValidationException>(() =>
            ReportDatasetValidator.Validate(
                dataset with
                {
                    Rows =
                    [
                        new ReportDatasetRow([new ReportValue(ReportValueTypes.Number, Number: 5m)]),
                    ],
                }));
        Assert.Equal("report.dataset.invalid", mismatchedCell.Code);

        var badTruncation = Assert.Throws<ReportingValidationException>(() =>
            ReportDatasetValidator.Validate(
                dataset with
                {
                    TotalRowCount = 5,
                    ReturnedRowCount = 1,
                    Truncated = false,
                }));
        Assert.Equal("report.dataset.invalid", badTruncation.Code);
    }

    [Fact]
    public void Document_model_validation_accepts_canonical_blocks_and_rejects_invalid_models()
    {
        var model = Model();
        Assert.NotNull(ReportDocumentValidator.Validate(model));

        var unknown = Assert.Throws<ReportingValidationException>(() =>
            ReportDocumentValidator.Validate(
                model with
                {
                    Sections = [new ReportDocumentBlock("raw_html")],
                }));
        Assert.Equal("report.block.unknown", unknown.Code);

        var badRow = Assert.Throws<ReportingValidationException>(() =>
            ReportDocumentValidator.Validate(
                model with
                {
                    Sections =
                    [
                        new ReportTableBlock(
                            "Bad table",
                            [new ReportTableColumn("name", "Name", ReportValueTypes.Text)],
                            [new ReportTableRow([])],
                            1,
                            Truncated: false),
                    ],
                    Assets = [],
                }));
        Assert.Equal("report.document.invalid", badRow.Code);

        var missingAsset = Assert.Throws<ReportingValidationException>(() =>
            ReportDocumentValidator.Validate(
                model with
                {
                    Sections = [new ReportImageBlock("missing", "Missing image")],
                    Assets = [],
                }));
        Assert.Equal("report.document.invalid", missingAsset.Code);
    }

    [Fact]
    public void Limits_and_identifier_normalization_reject_ambiguous_values()
    {
        var limits = ReportLimits.Default;
        Assert.Equal(60, limits.RenderTimeoutSeconds);
        Assert.NotNull(ReportCatalogValidator.ValidateLimits(limits));
        Assert.Equal("report.catalog.invalid", Assert.Throws<ReportingValidationException>(() =>
            ReportCatalogValidator.ValidateLimits(limits with { RenderTimeoutSeconds = 61 })).Code);

        Assert.Equal("report.identifier.invalid", Assert.Throws<ReportingValidationException>(() =>
            ReportingIdentifiers.Validate(" valid ", "id")).Code);
        var catalog = Catalog();
        Assert.Equal("report.catalog.invalid", Assert.Throws<ReportingValidationException>(() =>
            ReportCatalogValidator.Validate(catalog with
            {
                Datasets = [catalog.Datasets[0] with { Id = " operations.work_items " }],
            })).Code);
    }

    [Fact]
    public void Template_and_document_compatibility_validate_versions_and_capabilities()
    {
        var definition = Definition();
        var template = Template();
        ReportCompatibilityValidator.ValidateTemplate(definition, template);

        Assert.Equal("report.template.scope-mismatch", Assert.Throws<ReportingValidationException>(() =>
            ReportCompatibilityValidator.ValidateTemplate(
                definition,
                template with { OrganizationId = "org_b" })).Code);
        Assert.Equal("report.template.version-mismatch", Assert.Throws<ReportingValidationException>(() =>
            ReportCompatibilityValidator.ValidateTemplate(
                definition with { Template = new ReportTemplateReference("default-project", 2) },
                template)).Code);
        Assert.Equal("report.template.block-not-allowed", Assert.Throws<ReportingValidationException>(() =>
            ReportCompatibilityValidator.ValidateTemplate(
                definition,
                template with { AllowedBlocks = [ReportBlockKinds.Heading] })).Code);

        var binding = ReportCompatibilityValidator.ValidateTemplateBinding(
            new ReportTemplateBinding("default-project", 1, template));
        Assert.Equal("default-project", binding.TemplateKey);
        Assert.Equal("report.template.version-mismatch", Assert.Throws<ReportingValidationException>(() =>
            ReportCompatibilityValidator.ValidateTemplateBinding(
                new ReportTemplateBinding("other-template", 1, template))).Code);

        var model = Model();
        var full = new ReportRendererCapabilities(
            "xlsx.fake",
            "1.0.0",
            ReportFormats.Xlsx,
            new HashSet<string>(ReportBlockKinds.All, StringComparer.Ordinal));
        ReportCompatibilityValidator.ValidateRenderer(model, full);
        var small = new ReportRendererCapabilities(
            "xlsx.fake",
            "1.0.0",
            ReportFormats.Xlsx,
            new HashSet<string>([ReportBlockKinds.Heading, ReportBlockKinds.Paragraph], StringComparer.Ordinal));
        Assert.Equal("report.renderer.unsupported-block", Assert.Throws<ReportingValidationException>(() =>
            ReportCompatibilityValidator.ValidateRenderer(model, small)).Code);
    }

    [Fact]
    public void Renderer_contract_exposes_capabilities_and_has_no_operations_or_conductor_reference()
    {
        var renderer = new FakeRenderer();
        var capabilities = renderer.GetCapabilities();
        Assert.NotNull(ReportCompatibilityValidator.ValidateCapabilities(capabilities));
        Assert.Equal(ReportFormats.Xlsx, capabilities.Format);
        Assert.Equal("1.0.0", capabilities.RendererVersion);

        var references = typeof(ReportDefinition).Assembly
            .GetReferencedAssemblies()
            .Select(assembly => assembly.Name)
            .ToArray();
        Assert.DoesNotContain("StoryForge.Operations", references);
        Assert.DoesNotContain("StoryForge.Conductor", references);
    }

    private static ReportCatalog Catalog()
    {
        var dataset = new ReportDatasetDescriptor(
            "operations.work_items",
            "Work items",
            "Allowlisted operations work-item fields.",
            [
                new ReportFieldDescriptor(
                    "account_name",
                    "Account",
                    ReportValueTypes.Text,
                    ReportSensitivities.Internal,
                    Reportable: true,
                    MaxLength: 200),
                new ReportFieldDescriptor(
                    "amount",
                    "Amount",
                    ReportValueTypes.Number,
                    ReportSensitivities.Internal,
                    Reportable: true),
                new ReportFieldDescriptor(
                    "open",
                    "Open",
                    ReportValueTypes.Integer,
                    ReportSensitivities.Internal,
                    Reportable: true),
                new ReportFieldDescriptor(
                    "overdue",
                    "Overdue",
                    ReportValueTypes.Integer,
                    ReportSensitivities.Internal,
                    Reportable: true),
                new ReportFieldDescriptor(
                    "contact_email",
                    "Contact email",
                    ReportValueTypes.Text,
                    ReportSensitivities.Confidential,
                    Reportable: true,
                    MaxLength: 200),
                new ReportFieldDescriptor(
                    "secret_note",
                    "Secret note",
                    ReportValueTypes.Text,
                    ReportSensitivities.Restricted,
                    Reportable: false),
            ],
            DefaultRowLimit: 1000,
            MaxRowLimit: 5000);
        return new ReportCatalog(
            [dataset],
            new HashSet<string>(ReportBlockKinds.All, StringComparer.Ordinal));
    }

    private static ReportTemplate Template() =>
        new(
            ReportingSchemaVersions.Template,
            "org_a",
            "default-project",
            1,
            ReportDefinitionStatuses.Published,
            "Default project template",
            new ReportPageSettings(),
            new ReportTypography(
                ["Segoe UI", "Arial", "sans-serif"],
                10,
                new Dictionary<string, string> { ["primary"] = "#112233" }),
            HeaderText: null,
            FooterText: "Confidential report",
            LogoAssetId: null,
            AllowedBlocks: ReportBlockKinds.All.ToArray());

    private static ReportDefinition Definition() =>
        new(
            ReportingSchemaVersions.Definition,
            "org_a",
            "client-status-report",
            1,
            ReportDefinitionStatuses.Published,
            "Client status report",
            new ReportScope(ReportScopeKinds.Project),
            [ReportFormats.Xlsx, ReportFormats.Docx, ReportFormats.Pdf],
            [new ReportParameterDefinition("from", ReportValueTypes.DateTime, Required: false)],
            [
                new ReportBinding(
                    "workItems",
                    "operations.work_items",
                    new Dictionary<string, string?> { ["limit"] = "100" }),
            ],
            [
                new ReportSectionDefinition(ReportBlockKinds.Heading, Text: "Client status"),
                new ReportSectionDefinition(
                    ReportBlockKinds.Metrics,
                    Title: "Summary",
                    BindingId: "workItems",
                    Metrics: ["open", "overdue"]),
                new ReportSectionDefinition(
                    ReportBlockKinds.Table,
                    Title: "Work items",
                    BindingId: "workItems",
                    Columns: ["account_name", "amount"]),
            ],
            new ReportTemplateReference("default-project", 1));

    private static ReportDataset Dataset() =>
        new(
            "operations.work_items",
            "operations.work_items",
            [new ReportDatasetColumn("account_name", "Account", ReportValueTypes.Text, ReportSensitivities.Internal)],
            [new ReportDatasetRow([new ReportValue(ReportValueTypes.Text, Text: "Acme")])],
            TotalRowCount: 1,
            ReturnedRowCount: 1,
            Truncated: false,
            AsOf: Now,
            TimeZone: "UTC",
            SourceReferences:
            [
                new ReportSourceReference(
                    "project",
                    "proj_1",
                    null,
                    "project.metadata",
                    Now,
                    1),
            ]);

    private static ReportDocumentModel Model() =>
        new(
            ReportingSchemaVersions.DocumentModel,
            new ReportDocumentMetadata(
                "Client status report",
                "Weekly summary",
                "Acme",
                "Project A",
                Now,
                Now.AddMinutes(-1),
                "UTC",
                "en-US",
                "client-status-report",
                1,
                "default-project",
                1,
                "xlsx.closedxml",
                "1.0.0",
                ReportFormats.Xlsx,
                ReportSensitivities.Internal),
            [
                new ReportHeadingBlock("Client status"),
                new ReportParagraphBlock("Status summary"),
                new ReportKeyValueBlock("Summary", [new ReportKeyValueItem("status", "Status", "Active")]),
                new ReportMetricsBlock("Metrics", [new ReportMetricItem("open", "Open items", "3")]),
                new ReportTableBlock(
                    "Work items",
                    [new ReportTableColumn("account_name", "Account", ReportValueTypes.Text)],
                    [new ReportTableRow([new ReportValue(ReportValueTypes.Text, Text: "Acme")])],
                    1,
                    Truncated: false),
                new ReportImageBlock("logo", "Company logo"),
                new ReportPageBreakBlock(),
                new ReportLineageBlock(
                    "Lineage",
                    [new ReportLineageEntry("project", "proj_1", null, "Project", "Source")]),
                new ReportChartBlock(
                    "Trend",
                    ReportChartKinds.Bar,
                    [new ReportChartSeries("Open", [new ReportChartPoint("Week 1", 2m)])]),
            ],
            [new ReportDocumentAsset("logo", "image/png", "Company logo", [1, 2, 3])]);

    private sealed class FakeRenderer : IReportRenderer
    {
        public string RendererId => "xlsx.fake";

        public string RendererVersion => "1.0.0";

        public string Format => ReportFormats.Xlsx;

        public IReadOnlySet<string> SupportedBlocks { get; } =
            new HashSet<string>(ReportBlockKinds.All, StringComparer.Ordinal);

        public RenderResult Render(ReportDocumentModel model, ReportTemplateBinding template) =>
            new(
                [1, 2, 3],
                ReportFormats.MediaType(Format)!,
                "client-status-report.xlsx",
                [],
                "sha256:test");
    }
}
