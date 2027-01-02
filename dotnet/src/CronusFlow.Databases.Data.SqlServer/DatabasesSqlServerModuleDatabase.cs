using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using CronusFlow.Data;
using CronusFlow.Data.SqlServer;
using CronusFlow.Databases.Data;

namespace CronusFlow.Databases.Data.SqlServer;

public sealed class DatabasesSqlServerProvider : CronusFlowSqlServerProvider
{
    public DatabasesSqlServerProvider(CronusFlowSqlServerOptions options)
        : base(options)
    {
    }

    protected override void ConfigureModelCustomizer(DbContextOptionsBuilder builder) =>
        builder.ReplaceService<IModelCustomizer, DatabasesSqlServerModelCustomizer>();
}

internal sealed class DatabasesSqlServerModelCustomizer : CronusFlowSqlServerModelCustomizer
{
    private const string NameCollation = "Latin1_General_100_CI_AS";

    public DatabasesSqlServerModelCustomizer(ModelCustomizerDependencies dependencies)
        : base(dependencies)
    {
    }

    protected override IReadOnlyDictionary<string, string> GetCollationOverrides() =>
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["database_connections.name"] = NameCollation,
            ["database_saved_queries.name"] = NameCollation,
        };

    protected override void CustomizeModuleModel(ModelBuilder modelBuilder, IMutableModel model)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ArgumentNullException.ThrowIfNull(model);
        var entityByTable = model.GetEntityTypes()
            .Where(entityType => entityType.GetTableName() is not null)
            .GroupBy(entityType => entityType.GetTableName()!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        modelBuilder.Entity(entityByTable["database_connections"].ClrType)
            .HasIndex("OrganizationId", "Name")
            .HasDatabaseName("database_connections_org_name")
            .IsUnique()
            .HasFilter("status <> 'deleted'");
        modelBuilder.Entity(entityByTable["database_saved_queries"].ClrType)
            .HasIndex("OrganizationId", "Name")
            .HasDatabaseName("database_saved_queries_org_name")
            .IsUnique()
            .HasFilter("status <> 'deleted'");
    }
}

/// <summary>Host-owned SQL Server Databases schema path.</summary>
public static class DatabasesSqlServerModuleDatabase
{
    public const string ModuleName = DatabasesModuleDatabase.ModuleName;
    public const int SchemaVersion = DatabasesModuleDatabase.SchemaVersion;

    public static bool IsHostedEnabled(Func<string, string?>? environment = null) =>
        CronusFlowHostedModuleFlags.IsEnabled(ModuleName, environment);

    public static readonly CronusFlowSqlServerSchemaDefinition Definition = new(
        ModuleName,
        tenantScoped: true,
        triggers:
        [
            new CronusFlowSqlServerTrigger(
                "database_saved_queries_published_retarget",
                "database_saved_queries",
                """
                CREATE OR ALTER TRIGGER dbo.database_saved_queries_published_retarget
                ON dbo.database_saved_queries
                AFTER UPDATE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (
                        SELECT 1
                        FROM deleted AS d
                        WHERE d.published_version IS NOT NULL
                          AND (
                              NOT EXISTS (
                                  SELECT 1 FROM inserted AS i
                                  WHERE i.organization_id = d.organization_id
                                    AND i.query_id = d.query_id)
                              OR EXISTS (
                                  SELECT 1 FROM inserted AS i
                                  WHERE i.organization_id = d.organization_id
                                    AND i.query_id = d.query_id
                                    AND (
                                        i.connection_id <> d.connection_id
                                        OR ISNULL(i.project_id, N'') <> ISNULL(d.project_id, N'')))))
                        THROW 51001, 'published query parent cannot be retargeted', 1;
                END
                """),
            new CronusFlowSqlServerTrigger(
                "database_saved_query_versions_archived_immutable",
                "database_saved_query_versions",
                """
                CREATE OR ALTER TRIGGER dbo.database_saved_query_versions_archived_immutable
                ON dbo.database_saved_query_versions
                AFTER UPDATE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (SELECT 1 FROM deleted WHERE status = 'archived')
                        THROW 51002, 'archived query version is immutable', 1;
                END
                """),
            new CronusFlowSqlServerTrigger(
                "database_saved_query_versions_published_delete",
                "database_saved_query_versions",
                """
                CREATE OR ALTER TRIGGER dbo.database_saved_query_versions_published_delete
                ON dbo.database_saved_query_versions
                AFTER DELETE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (
                        SELECT 1
                        FROM deleted AS d
                        JOIN dbo.database_saved_queries AS q
                          ON q.organization_id = d.organization_id
                         AND q.query_id = d.query_id
                        WHERE d.status IN ('published', 'archived')
                          AND q.status <> 'deleted')
                        THROW 51003, 'published query version cannot be deleted', 1;
                END
                """),
            new CronusFlowSqlServerTrigger(
                "database_saved_query_versions_published_immutable",
                "database_saved_query_versions",
                """
                CREATE OR ALTER TRIGGER dbo.database_saved_query_versions_published_immutable
                ON dbo.database_saved_query_versions
                AFTER UPDATE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (
                        SELECT 1
                        FROM deleted AS d
                        WHERE d.status = 'published'
                          AND (
                              NOT EXISTS (
                                  SELECT 1 FROM inserted AS i
                                  WHERE i.organization_id = d.organization_id
                                    AND i.query_id = d.query_id
                                    AND i.version = d.version)
                              OR EXISTS (
                                  SELECT 1 FROM inserted AS i
                                  WHERE i.organization_id = d.organization_id
                                    AND i.query_id = d.query_id
                                    AND i.version = d.version
                                    AND (
                                        i.connection_id <> d.connection_id
                                        OR ISNULL(i.project_id, N'') <> ISNULL(d.project_id, N'')
                                        OR i.descriptor_hash <> d.descriptor_hash
                                        OR i.sql_text <> d.sql_text
                                        OR i.parameters_json <> d.parameters_json
                                        OR i.columns_json <> d.columns_json
                                        OR i.allowed_uses_json <> d.allowed_uses_json
                                        OR i.default_row_limit <> d.default_row_limit
                                        OR i.max_row_limit <> d.max_row_limit
                                        OR i.timeout_seconds <> d.timeout_seconds
                                        OR ISNULL(i.created_by, N'') <> ISNULL(d.created_by, N'')
                                        OR i.created_at <> d.created_at
                                        OR ISNULL(i.published_at, N'') <> ISNULL(d.published_at, N'')
                                        OR i.status NOT IN ('published', 'archived')
                                        OR (i.status = 'published' AND i.archived_at IS NOT NULL)
                                        OR (i.status = 'archived' AND i.archived_at IS NULL)))))
                        THROW 51004, 'published query version is immutable', 1;
                END
                """),
        ],
        collationOverrides: new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["database_connections.name"] = "Latin1_General_100_CI_AS",
            ["database_saved_queries.name"] = "Latin1_General_100_CI_AS",
        });

    public static CronusFlowSqlServerSchemaManifest CreateManifest() =>
        new(ModuleName, SchemaVersion);

    public static DatabasesDbContext CreateDbContext(DatabasesSqlServerProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var builder = new DbContextOptionsBuilder<DatabasesDbContext>();
        CronusFlowDbContextOptions.Apply(builder, provider);
        return new DatabasesDbContext(builder.Options);
    }

    public static DatabasesDbContext CreateDbContext(CronusFlowSqlServerOptions options) =>
        CreateDbContext(new DatabasesSqlServerProvider(options));

    public static CronusFlowModuleSchemaDescriptor CreateDescriptor(DatabasesSqlServerProvider provider)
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
            CreateDescriptor(new DatabasesSqlServerProvider(options)),
            Definition,
            CreateManifest(),
            cancellationToken);

    public static Task<CronusFlowSchemaValidation> ValidateCurrentSchemaAsync(
        CronusFlowSqlServerOptions options,
        CancellationToken cancellationToken) =>
        CronusFlowSqlServerModuleHost.ValidateCurrentSchemaAsync(
            options,
            CreateDescriptor(new DatabasesSqlServerProvider(options)),
            cancellationToken);

    public static Task ProvisionRolesAsync(
        CronusFlowSqlServerOptions options,
        CancellationToken cancellationToken) =>
        CronusFlowSqlServerModuleHost.ProvisionRolesAsync(
            options,
            CreateDescriptor(new DatabasesSqlServerProvider(options)),
            Definition,
            cancellationToken);

    public static Task<CronusFlowSqlServerUpgradeResult> UpgradeAsync(
        CronusFlowSqlServerOptions options,
        ICronusFlowSqlServerUpgradeSnapshotProvider snapshotProvider,
        CancellationToken cancellationToken) =>
        CronusFlowSqlServerModuleHost.UpgradeAsync(
            options,
            CreateDescriptor(new DatabasesSqlServerProvider(options)),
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
            CreateDescriptor(new DatabasesSqlServerProvider(options)),
            Definition,
            CreateManifest(),
            environment,
            cancellationToken);
}
