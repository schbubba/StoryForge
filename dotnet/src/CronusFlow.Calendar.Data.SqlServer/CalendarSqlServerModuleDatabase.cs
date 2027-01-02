using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using CronusFlow.Calendar.Data;
using CronusFlow.Data;
using CronusFlow.Data.SqlServer;

namespace CronusFlow.Calendar.Data.SqlServer;

public sealed class CalendarSqlServerProvider : CronusFlowSqlServerProvider
{
    public CalendarSqlServerProvider(CronusFlowSqlServerOptions options)
        : base(options)
    {
    }

    protected override void ConfigureModelCustomizer(DbContextOptionsBuilder builder) =>
        builder.ReplaceService<IModelCustomizer, CalendarSqlServerModelCustomizer>();
}

internal sealed class CalendarSqlServerModelCustomizer : CronusFlowSqlServerModelCustomizer
{
    public CalendarSqlServerModelCustomizer(ModelCustomizerDependencies dependencies)
        : base(dependencies)
    {
    }
}

/// <summary>Host-owned SQL Server Calendar schema path.</summary>
public static class CalendarSqlServerModuleDatabase
{
    public const string ModuleName = CalendarModuleDatabase.ModuleName;
    public const int SchemaVersion = CalendarModuleDatabase.SchemaVersion;

    public static bool IsHostedEnabled(Func<string, string?>? environment = null) =>
        CronusFlowHostedModuleFlags.IsEnabled(ModuleName, environment);

    public static readonly CronusFlowSqlServerSchemaDefinition Definition = new(
        ModuleName,
        tenantScoped: true);

    public static CronusFlowSqlServerSchemaManifest CreateManifest() =>
        new(
            ModuleName,
            SchemaVersion,
            [
                new CronusFlowSqlServerUpgradeStep(
                    "calendar_v1_to_v2_org_binding_external",
                    1,
                    2,
                    "Add the tenant/binding/external event lookup index.",
                    """
                    IF NOT EXISTS (
                        SELECT 1
                        FROM sys.indexes AS i
                        JOIN sys.tables AS t ON t.object_id = i.object_id
                        JOIN sys.schemas AS s ON s.schema_id = t.schema_id
                        WHERE s.name = N'dbo'
                          AND t.name = N'platform_sync_mappings'
                          AND i.name = N'platform_sync_mappings_org_binding_external')
                    BEGIN
                        CREATE NONCLUSTERED INDEX [platform_sync_mappings_org_binding_external]
                            ON [dbo].[platform_sync_mappings]
                                ([organization_id], [binding_id], [external_event_id]);
                    END
                    """),
            ]);

    public static CalendarDbContext CreateDbContext(CalendarSqlServerProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var builder = new DbContextOptionsBuilder<CalendarDbContext>();
        CronusFlowDbContextOptions.Apply(builder, provider);
        return new CalendarDbContext(builder.Options);
    }

    public static CalendarDbContext CreateDbContext(CronusFlowSqlServerOptions options) =>
        CreateDbContext(new CalendarSqlServerProvider(options));

    public static CronusFlowModuleSchemaDescriptor CreateDescriptor(CalendarSqlServerProvider provider)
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
            CreateDescriptor(new CalendarSqlServerProvider(options)),
            Definition,
            CreateManifest(),
            cancellationToken);

    public static Task<CronusFlowSchemaValidation> ValidateCurrentSchemaAsync(
        CronusFlowSqlServerOptions options,
        CancellationToken cancellationToken) =>
        CronusFlowSqlServerModuleHost.ValidateCurrentSchemaAsync(
            options,
            CreateDescriptor(new CalendarSqlServerProvider(options)),
            cancellationToken);

    public static Task ProvisionRolesAsync(
        CronusFlowSqlServerOptions options,
        CancellationToken cancellationToken) =>
        CronusFlowSqlServerModuleHost.ProvisionRolesAsync(
            options,
            CreateDescriptor(new CalendarSqlServerProvider(options)),
            Definition,
            cancellationToken);

    public static Task<CronusFlowSqlServerUpgradeResult> UpgradeAsync(
        CronusFlowSqlServerOptions options,
        ICronusFlowSqlServerUpgradeSnapshotProvider snapshotProvider,
        CancellationToken cancellationToken) =>
        CronusFlowSqlServerModuleHost.UpgradeAsync(
            options,
            CreateDescriptor(new CalendarSqlServerProvider(options)),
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
            CreateDescriptor(new CalendarSqlServerProvider(options)),
            Definition,
            CreateManifest(),
            environment,
            cancellationToken);
}
