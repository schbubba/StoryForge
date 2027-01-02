using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using CronusFlow.Data;
using CronusFlow.Data.SqlServer;
using CronusFlow.Operations.Data;

namespace CronusFlow.Operations.Data.SqlServer;

public sealed class OperationsSqlServerProvider : CronusFlowSqlServerProvider
{
    public OperationsSqlServerProvider(CronusFlowSqlServerOptions options)
        : base(options)
    {
    }

    protected override void ConfigureModelCustomizer(DbContextOptionsBuilder builder) =>
        builder.ReplaceService<IModelCustomizer, OperationsSqlServerModelCustomizer>();
}

internal sealed class OperationsSqlServerModelCustomizer : CronusFlowSqlServerModelCustomizer
{
    private const string NameCollation = "Latin1_General_100_CI_AS";

    public OperationsSqlServerModelCustomizer(ModelCustomizerDependencies dependencies)
        : base(dependencies)
    {
    }

    protected override IReadOnlyDictionary<string, string> GetCollationOverrides() =>
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["calendars.name"] = NameCollation,
            ["resource_types.name"] = NameCollation,
            ["resources.name"] = NameCollation,
        };

    protected override void CustomizeModuleModel(ModelBuilder modelBuilder, IMutableModel model)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ArgumentNullException.ThrowIfNull(model);
        var entityByTable = model.GetEntityTypes()
            .Where(entityType => entityType.GetTableName() is not null)
            .GroupBy(entityType => entityType.GetTableName()!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        var links = entityByTable["operation_links"];
        modelBuilder.Entity(links.ClrType)
            .Property<int>("TargetVersionKey")
            .HasColumnName("target_version_key")
            .HasComputedColumnSql("COALESCE([target_version], 0)", stored: true);
        modelBuilder.Entity(links.ClrType)
            .HasIndex(
                "OrganizationId",
                "SourceType",
                "SourceId",
                "TargetType",
                "TargetId",
                "Relation",
                "TargetVersionKey")
            .HasDatabaseName("operation_links_unique_target")
            .IsUnique();

        modelBuilder.Entity(entityByTable["calendars"].ClrType)
            .HasIndex("OrganizationId", "Name", "CalendarId")
            .HasDatabaseName("calendars_org_name");
        modelBuilder.Entity(entityByTable["resource_types"].ClrType)
            .HasIndex("OrganizationId", "Name", "ResourceTypeId")
            .HasDatabaseName("resource_types_org_name");
        modelBuilder.Entity(entityByTable["resources"].ClrType)
            .HasIndex("OrganizationId", "Name", "ResourceId")
            .HasDatabaseName("resources_org_name");
    }
}

/// <summary>Host-owned SQL Server Operations schema path.</summary>
public static class OperationsSqlServerModuleDatabase
{
    public const string ModuleName = OperationsModuleDatabase.ModuleName;
    public const int SchemaVersion = OperationsModuleDatabase.SchemaVersion;

    public static bool IsHostedEnabled(Func<string, string?>? environment = null) =>
        CronusFlowHostedModuleFlags.IsEnabled(ModuleName, environment);

    public static readonly CronusFlowSqlServerSchemaDefinition Definition = new(
        ModuleName,
        tenantScoped: true,
        tenantUnscopedTables: ["business_event_maintenance"],
        triggers:
        [
            new CronusFlowSqlServerTrigger(
                "business_events_append_only",
                "business_events",
                """
                CREATE OR ALTER TRIGGER dbo.business_events_append_only
                ON dbo.business_events
                AFTER DELETE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (SELECT 1 FROM deleted)
                       AND NOT EXISTS (SELECT 1 FROM dbo.business_event_maintenance WHERE singleton = 1)
                        THROW 51001, 'business event log is append-only', 1;
                END
                """),
            new CronusFlowSqlServerTrigger(
                "business_events_immutable",
                "business_events",
                """
                CREATE OR ALTER TRIGGER dbo.business_events_immutable
                ON dbo.business_events
                AFTER UPDATE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (SELECT 1 FROM deleted)
                        THROW 51002, 'business event is immutable', 1;
                END
                """),
            new CronusFlowSqlServerTrigger(
                "operation_type_versions_published_immutable",
                "operation_type_versions",
                """
                CREATE OR ALTER TRIGGER dbo.operation_type_versions_published_immutable
                ON dbo.operation_type_versions
                AFTER UPDATE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (SELECT 1 FROM deleted WHERE published_at IS NOT NULL)
                       AND (UPDATE(label) OR UPDATE(description) OR UPDATE(schema_json))
                        THROW 51003, 'published operation type version is immutable', 1;
                END
                """),
            new CronusFlowSqlServerTrigger(
                "record_type_versions_published_immutable",
                "record_type_versions",
                """
                CREATE OR ALTER TRIGGER dbo.record_type_versions_published_immutable
                ON dbo.record_type_versions
                AFTER UPDATE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (SELECT 1 FROM deleted WHERE published_at IS NOT NULL)
                       AND (UPDATE(label) OR UPDATE(description) OR UPDATE(schema_json))
                        THROW 51003, 'published record type version is immutable', 1;
                END
                """),
            new CronusFlowSqlServerTrigger(
                "rule_versions_append_only",
                "rule_versions",
                """
                CREATE OR ALTER TRIGGER dbo.rule_versions_append_only
                ON dbo.rule_versions
                AFTER DELETE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (SELECT 1 FROM deleted)
                       AND NOT EXISTS (SELECT 1 FROM dbo.business_event_maintenance WHERE singleton = 1)
                        THROW 51005, 'rule version is immutable', 1;
                END
                """),
            new CronusFlowSqlServerTrigger(
                "rule_versions_immutable",
                "rule_versions",
                """
                CREATE OR ALTER TRIGGER dbo.rule_versions_immutable
                ON dbo.rule_versions
                AFTER UPDATE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (SELECT 1 FROM deleted)
                        THROW 51005, 'rule version is immutable', 1;
                END
                """),
            new CronusFlowSqlServerTrigger(
                "work_item_decisions_recorded_immutable",
                "work_item_decisions",
                """
                CREATE OR ALTER TRIGGER dbo.work_item_decisions_recorded_immutable
                ON dbo.work_item_decisions
                AFTER UPDATE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (SELECT 1 FROM deleted WHERE status = 'recorded')
                        THROW 51006, 'recorded decision is immutable', 1;
                END
                """),
        ],
        collationOverrides: new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["calendars.name"] = "Latin1_General_100_CI_AS",
            ["resource_types.name"] = "Latin1_General_100_CI_AS",
            ["resources.name"] = "Latin1_General_100_CI_AS",
        });

    public static CronusFlowSqlServerSchemaManifest CreateManifest() =>
        new(ModuleName, SchemaVersion);

    public static OperationsDbContext CreateDbContext(OperationsSqlServerProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var builder = new DbContextOptionsBuilder<OperationsDbContext>();
        CronusFlowDbContextOptions.Apply(builder, provider);
        return new OperationsDbContext(builder.Options);
    }

    public static OperationsDbContext CreateDbContext(CronusFlowSqlServerOptions options) =>
        CreateDbContext(new OperationsSqlServerProvider(options));

    public static CronusFlowModuleSchemaDescriptor CreateDescriptor(OperationsSqlServerProvider provider)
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
            CreateDescriptor(new OperationsSqlServerProvider(options)),
            Definition,
            CreateManifest(),
            cancellationToken);

    public static Task<CronusFlowSchemaValidation> ValidateCurrentSchemaAsync(
        CronusFlowSqlServerOptions options,
        CancellationToken cancellationToken) =>
        CronusFlowSqlServerModuleHost.ValidateCurrentSchemaAsync(
            options,
            CreateDescriptor(new OperationsSqlServerProvider(options)),
            cancellationToken);

    public static Task ProvisionRolesAsync(
        CronusFlowSqlServerOptions options,
        CancellationToken cancellationToken) =>
        CronusFlowSqlServerModuleHost.ProvisionRolesAsync(
            options,
            CreateDescriptor(new OperationsSqlServerProvider(options)),
            Definition,
            cancellationToken);

    public static Task<CronusFlowSqlServerUpgradeResult> UpgradeAsync(
        CronusFlowSqlServerOptions options,
        ICronusFlowSqlServerUpgradeSnapshotProvider snapshotProvider,
        CancellationToken cancellationToken) =>
        CronusFlowSqlServerModuleHost.UpgradeAsync(
            options,
            CreateDescriptor(new OperationsSqlServerProvider(options)),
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
            CreateDescriptor(new OperationsSqlServerProvider(options)),
            Definition,
            CreateManifest(),
            environment,
            cancellationToken);
}
