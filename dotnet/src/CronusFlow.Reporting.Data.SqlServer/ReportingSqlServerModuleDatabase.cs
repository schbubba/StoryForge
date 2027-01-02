using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using CronusFlow.Data;
using CronusFlow.Data.SqlServer;
using CronusFlow.Reporting.Data;

namespace CronusFlow.Reporting.Data.SqlServer;

public sealed class ReportingSqlServerProvider : CronusFlowSqlServerProvider
{
    public ReportingSqlServerProvider(CronusFlowSqlServerOptions options)
        : base(options)
    {
    }

    protected override void ConfigureModelCustomizer(DbContextOptionsBuilder builder) =>
        builder.ReplaceService<IModelCustomizer, ReportingSqlServerModelCustomizer>();
}

internal sealed class ReportingSqlServerModelCustomizer : CronusFlowSqlServerModelCustomizer
{
    public ReportingSqlServerModelCustomizer(ModelCustomizerDependencies dependencies)
        : base(dependencies)
    {
    }
}

/// <summary>Host-owned SQL Server Reporting schema path.</summary>
public static class ReportingSqlServerModuleDatabase
{
    public const string ModuleName = ReportingModuleDatabase.ModuleName;
    public const int SchemaVersion = ReportingModuleDatabase.SchemaVersion;

    public static bool IsHostedEnabled(Func<string, string?>? environment = null) =>
        CronusFlowHostedModuleFlags.IsEnabled(ModuleName, environment);

    public static readonly CronusFlowSqlServerSchemaDefinition Definition = new(
        ModuleName,
        tenantScoped: true,
        tenantUnscopedTables: ["reporting_cleanup_state"],
        triggers:
        [
            new CronusFlowSqlServerTrigger(
                "report_definition_versions_draft_insert",
                "report_definition_versions",
                """
                CREATE OR ALTER TRIGGER dbo.report_definition_versions_draft_insert
                ON dbo.report_definition_versions
                AFTER INSERT
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (
                        SELECT 1
                        FROM inserted
                        WHERE status <> N'draft' OR published_at IS NOT NULL)
                        THROW 51101, 'new report definition versions must start as drafts', 1;
                END
                """),
            new CronusFlowSqlServerTrigger(
                "report_definition_versions_no_draft_rollback",
                "report_definition_versions",
                """
                CREATE OR ALTER TRIGGER dbo.report_definition_versions_no_draft_rollback
                ON dbo.report_definition_versions
                AFTER UPDATE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (
                        SELECT 1
                        FROM inserted AS i
                        JOIN deleted AS d
                          ON d.organization_id = i.organization_id
                         AND d.report_key = i.report_key
                         AND d.version = i.version
                        WHERE i.status = N'draft' AND d.status <> N'draft')
                        THROW 51102, 'published report definition version cannot return to draft', 1;
                END
                """),
            new CronusFlowSqlServerTrigger(
                "report_definition_versions_published_delete",
                "report_definition_versions",
                """
                CREATE OR ALTER TRIGGER dbo.report_definition_versions_published_delete
                ON dbo.report_definition_versions
                AFTER DELETE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (SELECT 1 FROM deleted WHERE published_at IS NOT NULL)
                        THROW 51103, 'published report definition version is immutable', 1;
                END
                """),
            new CronusFlowSqlServerTrigger(
                "report_definition_versions_published_immutable",
                "report_definition_versions",
                """
                CREATE OR ALTER TRIGGER dbo.report_definition_versions_published_immutable
                ON dbo.report_definition_versions
                AFTER UPDATE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF (UPDATE(organization_id) OR UPDATE(report_key) OR UPDATE(version) OR UPDATE(definition_json))
                       AND EXISTS (SELECT 1 FROM deleted WHERE published_at IS NOT NULL)
                        THROW 51104, 'published report definition version is immutable', 1;
                END
                """),
            new CronusFlowSqlServerTrigger(
                "report_template_versions_draft_insert",
                "report_template_versions",
                """
                CREATE OR ALTER TRIGGER dbo.report_template_versions_draft_insert
                ON dbo.report_template_versions
                AFTER INSERT
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (
                        SELECT 1
                        FROM inserted
                        WHERE status <> N'draft' OR published_at IS NOT NULL)
                        THROW 51105, 'new report template versions must start as drafts', 1;
                END
                """),
            new CronusFlowSqlServerTrigger(
                "report_template_versions_no_draft_rollback",
                "report_template_versions",
                """
                CREATE OR ALTER TRIGGER dbo.report_template_versions_no_draft_rollback
                ON dbo.report_template_versions
                AFTER UPDATE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (
                        SELECT 1
                        FROM inserted AS i
                        JOIN deleted AS d
                          ON d.organization_id = i.organization_id
                         AND d.template_key = i.template_key
                         AND d.version = i.version
                        WHERE i.status = N'draft' AND d.status <> N'draft')
                        THROW 51106, 'published report template version cannot return to draft', 1;
                END
                """),
            new CronusFlowSqlServerTrigger(
                "report_template_versions_published_delete",
                "report_template_versions",
                """
                CREATE OR ALTER TRIGGER dbo.report_template_versions_published_delete
                ON dbo.report_template_versions
                AFTER DELETE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (SELECT 1 FROM deleted WHERE published_at IS NOT NULL)
                        THROW 51107, 'published report template version is immutable', 1;
                END
                """),
            new CronusFlowSqlServerTrigger(
                "report_template_versions_published_immutable",
                "report_template_versions",
                """
                CREATE OR ALTER TRIGGER dbo.report_template_versions_published_immutable
                ON dbo.report_template_versions
                AFTER UPDATE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF (UPDATE(organization_id) OR UPDATE(template_key) OR UPDATE(version) OR UPDATE(template_json))
                       AND EXISTS (SELECT 1 FROM deleted WHERE published_at IS NOT NULL)
                        THROW 51108, 'published report template version is immutable', 1;
                END
                """)
        ]);

    public static CronusFlowSqlServerSchemaManifest CreateManifest() =>
        new(ModuleName, SchemaVersion);

    public static ReportingDbContext CreateDbContext(ReportingSqlServerProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var builder = new DbContextOptionsBuilder<ReportingDbContext>();
        CronusFlowDbContextOptions.Apply(builder, provider);
        return new ReportingDbContext(builder.Options);
    }

    public static ReportingDbContext CreateDbContext(CronusFlowSqlServerOptions options) =>
        CreateDbContext(new ReportingSqlServerProvider(options));

    public static CronusFlowModuleSchemaDescriptor CreateDescriptor(ReportingSqlServerProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return new CronusFlowModuleSchemaDescriptor(
            ModuleName,
            fileName: null,
            SchemaVersion,
            CronusFlowDataProvider.SqlServer,
            _ => CreateDbContext(provider),
            (context, cancellationToken) => CronusFlowSqlServerSchemaApplicator
                .ApplySchemaExtensionsAsync(context, Definition, cancellationToken),
            (context, cancellationToken) => CronusFlowSqlServerSchemaValidator
                .ValidateAsync(context, Definition, cancellationToken));
    }

    public static Task<CronusFlowSchemaInitializationResult> InitializeAsync(
        CronusFlowSqlServerOptions options,
        CancellationToken cancellationToken) =>
        CronusFlowSqlServerModuleHost.InitializeAsync(
            options,
            CreateDescriptor(new ReportingSqlServerProvider(options)),
            Definition,
            CreateManifest(),
            cancellationToken);

    public static Task<CronusFlowSchemaValidation> ValidateCurrentSchemaAsync(
        CronusFlowSqlServerOptions options,
        CancellationToken cancellationToken) =>
        CronusFlowSqlServerModuleHost.ValidateCurrentSchemaAsync(
            options,
            CreateDescriptor(new ReportingSqlServerProvider(options)),
            cancellationToken);

    public static Task ProvisionRolesAsync(
        CronusFlowSqlServerOptions options,
        CancellationToken cancellationToken) =>
        CronusFlowSqlServerModuleHost.ProvisionRolesAsync(
            options,
            CreateDescriptor(new ReportingSqlServerProvider(options)),
            Definition,
            cancellationToken);

    public static Task<CronusFlowSqlServerUpgradeResult> UpgradeAsync(
        CronusFlowSqlServerOptions options,
        ICronusFlowSqlServerUpgradeSnapshotProvider snapshotProvider,
        CancellationToken cancellationToken) =>
        CronusFlowSqlServerModuleHost.UpgradeAsync(
            options,
            CreateDescriptor(new ReportingSqlServerProvider(options)),
            Definition,
            CreateManifest(),
            snapshotProvider,
            cancellationToken);

    public static Task ValidateStartupAsync(
        CronusFlowSqlServerOptions options,
        CancellationToken cancellationToken) =>
        ValidateStartupAsync(options, environment: null, cancellationToken);

    public static Task ValidateStartupAsync(
        CronusFlowSqlServerOptions options,
        Func<string, string?>? environment,
        CancellationToken cancellationToken) =>
        CronusFlowSqlServerModuleHost.ValidateStartupAsync(
            ModuleName,
            options,
            CreateDescriptor(new ReportingSqlServerProvider(options)),
            Definition,
            CreateManifest(),
            environment,
            cancellationToken);
}
