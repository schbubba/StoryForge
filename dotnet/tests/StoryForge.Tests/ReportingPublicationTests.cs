using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.Reporting;
using StoryForge.Reporting.Audit;

namespace StoryForge.Tests;

/// <summary>R6 publication, branding, validation and project override tests.</summary>
public sealed class ReportingPublicationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Branding_and_template_validation_reject_unsafe_assets_and_markup()
    {
        var branding = ReportBrandingDefaults.Create("org_a");
        Assert.NotNull(ReportBrandingValidator.Validate(branding));

        var withLogo = branding with
        {
            Logo = new ReportBrandingLogo("logo-1", "image/png", 1024, "Company logo"),
        };
        Assert.NotNull(ReportBrandingValidator.Validate(withLogo));
        var template = Template("org_a") with { LogoAssetId = "logo-1" };
        ReportTemplateValidator.Validate(template, withLogo);

        Assert.NotNull(ReportTemplateValidator.Validate(template));
        Assert.Equal("report.template.logo-not-found", Assert.Throws<ReportingValidationException>(() =>
            ReportTemplateValidator.Validate(template, branding)).Code);
        Assert.Equal("report.branding.logo.invalid", Assert.Throws<ReportingValidationException>(() =>
            ReportBrandingValidator.Validate(withLogo with
            {
                Logo = withLogo.Logo with { MediaType = "image/svg+xml" },
            })).Code);
        Assert.Equal("report.branding.logo.invalid", Assert.Throws<ReportingValidationException>(() =>
            ReportBrandingValidator.Validate(withLogo with
            {
                Logo = withLogo.Logo with { ByteLength = ReportingLimits.MaxAssetBytes + 1 },
            })).Code);
        Assert.Equal("report.branding.logo.invalid", Assert.Throws<ReportingValidationException>(() =>
            ReportBrandingValidator.Validate(withLogo with
            {
                Logo = withLogo.Logo with { AltText = "<script>alert(1)</script>" },
            })).Code);
        Assert.Equal("report.branding.invalid", Assert.Throws<ReportingValidationException>(() =>
            ReportBrandingValidator.Validate(branding with
            {
                Colors = new Dictionary<string, string> { ["primary"] = "url(https://evil.example/x)" },
            })).Code);
        Assert.Equal("report.branding.invalid", Assert.Throws<ReportingValidationException>(() =>
            ReportBrandingValidator.Validate(branding with { HeaderText = "https://evil.example/x" })).Code);

        Assert.Equal("report.template.unsafe-field", Assert.Throws<ReportingValidationException>(() =>
            ReportTemplateValidator.Validate(Template("org_a") with
            {
                Typography = new ReportTypography(["Comic Sans"], 10),
            })).Code);
        Assert.Equal("report.template.unsafe-field", Assert.Throws<ReportingValidationException>(() =>
            ReportTemplateValidator.Validate(Template("org_a") with
            {
                FooterText = "url(https://evil.example/x)",
            })).Code);
    }

    [Fact]
    public void Definition_validation_checks_catalog_fields_sensitivity_and_renderers()
    {
        var catalog = ReportCatalogDefaults.Create();
        var definition = Definition("org_a");
        ReportDefinitionValidator.Validate(definition, catalog);

        Assert.Equal("report.binding.not_found", Assert.Throws<ReportingValidationException>(() =>
            ReportDefinitionValidator.Validate(
                definition with
                {
                    Bindings =
                    [
                        new ReportBinding("workItems", "operations.unknown", new Dictionary<string, string?>()),
                    ],
                    Sections =
                    [
                        new ReportSectionDefinition(
                            ReportBlockKinds.Table,
                            BindingId: "workItems",
                            Columns: ["status"]),
                    ],
                },
                catalog)).Code);
        Assert.Equal("report.field.not_found", Assert.Throws<ReportingValidationException>(() =>
            ReportDefinitionValidator.Validate(
                definition with
                {
                    Sections =
                    [
                        new ReportSectionDefinition(
                            ReportBlockKinds.Table,
                            BindingId: "workItems",
                            Columns: ["missing_field"]),
                    ],
                },
                catalog)).Code);
        Assert.Equal("report.field.not_found", Assert.Throws<ReportingValidationException>(() =>
            ReportDefinitionValidator.Validate(
                definition with
                {
                    Sections =
                    [
                        new ReportSectionDefinition(
                            ReportBlockKinds.Metrics,
                            BindingId: "workItems",
                            Metrics: ["missing_metric"]),
                    ],
                },
                catalog)).Code);
        Assert.Equal("report.field.not_allowed", Assert.Throws<ReportingValidationException>(() =>
            ReportDefinitionValidator.Validate(
                definition with { Sensitivity = ReportSensitivities.Public },
                catalog)).Code);

        var onlyXlsx = new[]
        {
            new ReportRendererCapabilities(
                "xlsx.test",
                "1.0.0",
                ReportFormats.Xlsx,
                new HashSet<string>([ReportBlockKinds.Heading], StringComparer.Ordinal)),
        };
        Assert.Equal("report.renderer.unsupported-block", Assert.Throws<ReportingValidationException>(() =>
            ReportCompatibilityValidator.ValidateRenderers(definition, onlyXlsx)).Code);
        Assert.Equal("report.renderer.unsupported-format", Assert.Throws<ReportingValidationException>(() =>
            ReportCompatibilityValidator.ValidateRenderers(
                definition with { Formats = [ReportFormats.Pdf] },
                onlyXlsx)).Code);
        Assert.Equal("report.renderer.unsupported-block", Assert.Throws<ReportingValidationException>(() =>
            ReportCompatibilityValidator.ValidateTemplateCapabilities(
                Template("org_a") with { AllowedBlocks = ReportBlockKinds.All.ToArray() },
                onlyXlsx)).Code);
    }

    [Fact]
    public void Publication_service_enforces_versions_validation_and_branding()
    {
        using var temp = new TempDirectory();
        var store = new ReportingStore(Path.Combine(temp.Path, "reporting.db"));
        var service = new ReportPublicationService(store);
        Assert.Equal(4, store.AppliedMigrations().Count);
        Assert.Equal(4, store.SchemaVersion);

        Assert.Equal("report.template.invalid", Assert.Throws<ReportingValidationException>(() =>
            ReportTemplateValidator.Validate(
                Template("org_a") with
                {
                    Typography = new ReportTypography(["Segoe UI", "Arial"], 10),
                })).Code);

        var defaultBranding = service.GetBranding("org_a");
        Assert.Equal(ReportingSchemaVersions.Branding, defaultBranding.SchemaVersion);
        var logoBranding = defaultBranding with
        {
            Logo = new ReportBrandingLogo("logo-1", "image/png", 2048, "Company logo"),
        };
        var storedBranding = service.SetBranding(logoBranding, Now);
        Assert.Equal(Now, storedBranding.UpdatedAt);

        var templateWithLogo = Template("org_a") with { LogoAssetId = "logo-1" };
        var templateDraft = service.CreateTemplateDraft(
            templateWithLogo with { Version = 0 },
            Now.AddMinutes(1));
        Assert.Equal(1, templateDraft.Template.Version);
        Assert.Equal(ReportDefinitionStatuses.Draft, templateDraft.Template.Status);

        Assert.Equal("report.template.unsafe-field", Assert.Throws<ReportingValidationException>(() =>
            service.CreateTemplateDraft(
                Template("org_a") with
                {
                    Version = 2,
                    Typography = new ReportTypography(["Arial", "sans-serif"], 10)
                    {
                        Colors = new Dictionary<string, string> { ["primary"] = "expression(alert(1))" },
                    },
                },
                Now)).Code);

        var definitionDraft = service.CreateDefinitionDraft(
            Definition("org_a") with { Version = 0 },
            Now.AddMinutes(2));
        Assert.Equal(1, definitionDraft.Definition.Version);
        Assert.Equal("report.template.not-published", Assert.Throws<ReportingValidationException>(() =>
            service.PublishDefinition("org_a", "client-status-report", 1, Now.AddMinutes(3))).Code);

        var publishedTemplate = service.PublishTemplate(
            "org_a",
            "default-project",
            1,
            Now.AddMinutes(3))!;
        Assert.Equal(ReportDefinitionStatuses.Published, publishedTemplate.Template.Status);
        var updatedDefinition = service.UpdateDefinitionDraft(
            definitionDraft.Definition with { Title = "Updated client report" },
            Now.AddMinutes(4))!;
        Assert.Equal("Updated client report", updatedDefinition.Definition.Title);
        var publishedDefinition = service.PublishDefinition(
            "org_a",
            "client-status-report",
            1,
            Now.AddMinutes(5))!;
        Assert.Equal(ReportDefinitionStatuses.Published, publishedDefinition.Definition.Status);
        Assert.NotNull(publishedDefinition.PublishedAt);
        Assert.Equal("report.version.immutable", Assert.Throws<ReportingConflictException>(() =>
            service.UpdateDefinitionDraft(
                definitionDraft.Definition with { Title = "Changed" },
                Now.AddMinutes(6))).Code);
        Assert.Equal(
            "Updated client report",
            service.GetDefinitionVersion("org_a", "client-status-report", 1)!.Definition.Title);

        var nextDefinition = service.CreateDefinitionDraft(
            Definition("org_a") with { Version = 0, Title = "Second version" },
            Now.AddMinutes(7));
        Assert.Equal(2, nextDefinition.Definition.Version);
        var archived = service.ArchiveDefinition(
            "org_a",
            "client-status-report",
            1,
            Now.AddMinutes(8))!;
        Assert.Equal(ReportDefinitionStatuses.Archived, archived.Definition.Status);
        Assert.Equal("report.version.immutable", Assert.Throws<ReportingConflictException>(() =>
            service.PublishDefinition("org_a", "client-status-report", 1, Now.AddMinutes(9))).Code);

        Assert.Equal("report.project-template.not-found", Assert.Throws<ReportingValidationException>(() =>
            service.SetProjectTemplateOverride(
                "org_a",
                "proj_1",
                "default-project",
                2,
                Now.AddMinutes(10))).Code);
        var overrideRecord = service.SetProjectTemplateOverride(
            "org_a",
            "proj_1",
            "default-project",
            1,
            Now.AddMinutes(10));
        Assert.Equal("default-project", overrideRecord.TemplateKey);
        Assert.Equal(1, overrideRecord.TemplateVersion);
        Assert.Equal(1, service.GetProjectTemplateOverride("org_a", "proj_1")!.TemplateVersion);
        Assert.True(store.ClearProjectTemplateOverride("org_a", "proj_1"));
        Assert.Null(service.GetProjectTemplateOverride("org_a", "proj_1"));

        service.SetBranding(defaultBranding, Now.AddMinutes(11));
        Assert.Equal("report.template.logo-not-found", Assert.Throws<ReportingValidationException>(() =>
            service.CreateDefinitionDraft(
                Definition("org_a") with
                {
                    ReportKey = "logo-after-branding",
                    Version = 0,
                },
                Now.AddMinutes(11))).Code);
    }

    [Fact]
    public void Publication_service_rejects_missing_branding_logo_and_renderer_capabilities()
    {
        using var temp = new TempDirectory();
        var store = new ReportingStore(Path.Combine(temp.Path, "reporting.db"));
        var service = new ReportPublicationService(store);
        Assert.Equal("report.template.logo-not-found", Assert.Throws<ReportingValidationException>(() =>
            service.CreateTemplateDraft(
                Template("org_a") with { LogoAssetId = "logo-1" },
                Now)).Code);

        var limitedRenderers = new[]
        {
            new ReportRendererCapabilities(
                "xlsx.limited",
                "1.0.0",
                ReportFormats.Xlsx,
                new HashSet<string>([ReportBlockKinds.Heading], StringComparer.Ordinal)),
        };
        var limited = new ReportPublicationService(store, renderers: limitedRenderers);
        Assert.Equal("report.renderer.unsupported-block", Assert.Throws<ReportingValidationException>(() =>
            limited.CreateTemplateDraft(Template("org_a"), Now)).Code);
    }

    [Fact]
    public void Branding_and_override_store_round_trip_through_reporting_database()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "reporting.db");
        var store = new ReportingStore(path);
        Assert.Equal(
            [
                "reporting_foundation",
                "reporting_branding_and_project_overrides",
                "reporting_generation_requests",
                "reporting_generation_audit_outbox",
            ],
            store.AppliedMigrations().Select(item => item.Name));
        var branding = ReportBrandingDefaults.Create("org_a") with
        {
            HeaderText = "Confidential",
            Logo = new ReportBrandingLogo("logo-1", "image/webp", 4096, "Logo"),
        };
        store.SetBranding(branding, Now);
        var stored = store.GetBranding("org_a")!;
        Assert.Equal("Confidential", stored.Branding.HeaderText);
        Assert.Equal("image/webp", stored.Branding.Logo!.MediaType);
        Assert.Null(store.GetBranding("org_b"));
    }

    [Fact]
    public void Project_template_override_routes_require_reporting_permissions()
    {
        Assert.True(RbacRoutePolicy.TryGetRequirement(
            "GET",
            "/api/organizations/{organizationId}/reporting/projects/{projectId}/template",
            out var read));
        Assert.Equal(RbacPermissions.ReportingRead, read.Permission);
        Assert.Equal(RbacScopeKind.Organization, read.Kind);
        Assert.False(read.HumanOnly);

        Assert.True(RbacRoutePolicy.TryGetRequirement(
            "PUT",
            "/api/organizations/{organizationId}/reporting/projects/{projectId}/template",
            out var write));
        Assert.Equal(RbacPermissions.ReportingManage, write.Permission);
        Assert.Equal(RbacScopeKind.Organization, write.Kind);
        Assert.True(write.HumanOnly);
    }

    private static ReportTemplate Template(string organizationId) =>
        new(
            ReportingSchemaVersions.Template,
            organizationId,
            "default-project",
            1,
            ReportDefinitionStatuses.Draft,
            "Default project template",
            new ReportPageSettings(),
            new ReportTypography(
                ["Segoe UI", "Arial", "sans-serif"],
                10,
                new Dictionary<string, string> { ["primary"] = "#112233" }),
            HeaderText: "Confidential",
            FooterText: "Generated report",
            LogoAssetId: null,
            AllowedBlocks: ReportBlockKinds.All.ToArray());

    private static ReportDefinition Definition(string organizationId) =>
        new(
            ReportingSchemaVersions.Definition,
            organizationId,
            "client-status-report",
            1,
            ReportDefinitionStatuses.Draft,
            "Client status report",
            new ReportScope(ReportScopeKinds.Project),
            [ReportFormats.Xlsx],
            [],
            [
                new ReportBinding(
                    "workItems",
                    "operations.work_items",
                    new Dictionary<string, string?>()),
            ],
            [
                new ReportSectionDefinition(ReportBlockKinds.Heading, Text: "Client status"),
                new ReportSectionDefinition(
                    ReportBlockKinds.Table,
                    Title: "Work items",
                    BindingId: "workItems",
                    Columns: ["status"]),
            ],
            new ReportTemplateReference("default-project", 1));

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-reporting-publication-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
