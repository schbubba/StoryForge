using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using CronusFlow.Data;
using CronusFlow.Data.SqlServer;
using CronusFlow.Workforce.Data;

namespace CronusFlow.Workforce.Data.SqlServer;

public sealed class WorkforceSqlServerProvider : CronusFlowSqlServerProvider
{
    public WorkforceSqlServerProvider(CronusFlowSqlServerOptions options)
        : base(options)
    {
    }

    protected override void ConfigureModelCustomizer(DbContextOptionsBuilder builder) =>
        builder.ReplaceService<IModelCustomizer, WorkforceSqlServerModelCustomizer>();
}

internal sealed class WorkforceSqlServerModelCustomizer : CronusFlowSqlServerModelCustomizer
{
    public WorkforceSqlServerModelCustomizer(ModelCustomizerDependencies dependencies)
        : base(dependencies)
    {
    }

    protected override void CustomizeModuleModel(ModelBuilder modelBuilder, IMutableModel model)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ArgumentNullException.ThrowIfNull(model);
        var bridgeRuns = EntityByTable(model, "workforce_bridge_runs");
        modelBuilder.Entity(bridgeRuns.ClrType)
            .HasIndex("OrganizationId")
            .HasDatabaseName("workforce_bridge_runs_org");
    }
}

/// <summary>Host-owned SQL Server Workforce schema path.</summary>
public static class WorkforceSqlServerModuleDatabase
{
    public const string ModuleName = WorkforceModuleDatabase.ModuleName;
    public const int SchemaVersion = WorkforceModuleDatabase.SchemaVersion;

    public static bool IsHostedEnabled(Func<string, string?>? environment = null) =>
        CronusFlowHostedModuleFlags.IsEnabled(ModuleName, environment);

    public static readonly CronusFlowSqlServerSchemaDefinition Definition = new(
        ModuleName,
        tenantScoped: true,
        triggers:
        [
            new CronusFlowSqlServerTrigger(
                "agent_lifecycle_events_no_delete",
                "agent_lifecycle_events",
                """
                CREATE OR ALTER TRIGGER dbo.agent_lifecycle_events_no_delete
                ON dbo.agent_lifecycle_events
                AFTER DELETE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (SELECT 1 FROM deleted)
                        THROW 51001, 'agent_lifecycle_events is append-only', 1;
                END
                """),
            new CronusFlowSqlServerTrigger(
                "agent_lifecycle_events_no_update",
                "agent_lifecycle_events",
                """
                CREATE OR ALTER TRIGGER dbo.agent_lifecycle_events_no_update
                ON dbo.agent_lifecycle_events
                AFTER UPDATE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (SELECT 1 FROM deleted)
                        THROW 51002, 'agent_lifecycle_events is append-only', 1;
                END
                """),
        ]);

    public static CronusFlowSqlServerSchemaManifest CreateManifest() =>
        new(ModuleName, SchemaVersion);

    public static WorkforceDbContext CreateDbContext(WorkforceSqlServerProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var builder = new DbContextOptionsBuilder<WorkforceDbContext>();
        CronusFlowDbContextOptions.Apply(builder, provider);
        return new WorkforceDbContext(builder.Options);
    }

    public static WorkforceDbContext CreateDbContext(CronusFlowSqlServerOptions options) =>
        CreateDbContext(new WorkforceSqlServerProvider(options));

    public static CronusFlowModuleSchemaDescriptor CreateDescriptor(WorkforceSqlServerProvider provider)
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
            CreateDescriptor(new WorkforceSqlServerProvider(options)),
            Definition,
            CreateManifest(),
            cancellationToken);

    public static Task<CronusFlowSchemaValidation> ValidateCurrentSchemaAsync(
        CronusFlowSqlServerOptions options,
        CancellationToken cancellationToken) =>
        CronusFlowSqlServerModuleHost.ValidateCurrentSchemaAsync(
            options,
            CreateDescriptor(new WorkforceSqlServerProvider(options)),
            cancellationToken);

    public static Task ProvisionRolesAsync(
        CronusFlowSqlServerOptions options,
        CancellationToken cancellationToken) =>
        CronusFlowSqlServerModuleHost.ProvisionRolesAsync(
            options,
            CreateDescriptor(new WorkforceSqlServerProvider(options)),
            Definition,
            cancellationToken);

    public static Task<CronusFlowSqlServerUpgradeResult> UpgradeAsync(
        CronusFlowSqlServerOptions options,
        ICronusFlowSqlServerUpgradeSnapshotProvider snapshotProvider,
        CancellationToken cancellationToken) =>
        CronusFlowSqlServerModuleHost.UpgradeAsync(
            options,
            CreateDescriptor(new WorkforceSqlServerProvider(options)),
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
            CreateDescriptor(new WorkforceSqlServerProvider(options)),
            Definition,
            CreateManifest(),
            environment,
            cancellationToken);
}
