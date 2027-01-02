using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using CronusFlow.Data;
using CronusFlow.Data.SqlServer;
using CronusFlow.Platform.Data;

namespace CronusFlow.Platform.Data.SqlServer;

public sealed class PlatformSqlServerProvider : CronusFlowSqlServerProvider
{
    public PlatformSqlServerProvider(CronusFlowSqlServerOptions options)
        : base(options)
    {
    }

    protected override void ConfigureModelCustomizer(DbContextOptionsBuilder builder) =>
        builder.ReplaceService<IModelCustomizer, PlatformSqlServerModelCustomizer>();
}

internal sealed class PlatformSqlServerModelCustomizer : CronusFlowSqlServerModelCustomizer
{
    public PlatformSqlServerModelCustomizer(ModelCustomizerDependencies dependencies)
        : base(dependencies)
    {
    }
}

/// <summary>Host-owned SQL Server Platform control-plane schema path.</summary>
public static class PlatformSqlServerModuleDatabase
{
    public const string ModuleName = PlatformModuleDatabase.ModuleName;
    public const int SchemaVersion = PlatformModuleDatabase.SchemaVersion;

    public static bool IsHostedEnabled(Func<string, string?>? environment = null) =>
        CronusFlowHostedModuleFlags.IsEnabled(ModuleName, environment);

    public static readonly CronusFlowSqlServerSchemaDefinition Definition = new(
        ModuleName,
        tenantScoped: false,
        extensionSql:
        [
            """
            IF NOT EXISTS (SELECT 1 FROM dbo.data_regions WHERE region_id = N'us-east-1')
            INSERT INTO dbo.data_regions (region_id, provider, location, status, residency_label, is_default)
            VALUES (N'us-east-1', N'storyforge', N'us-east-1', N'active', N'us', 1);
            """,
            """
            IF NOT EXISTS (SELECT 1 FROM dbo.data_regions WHERE region_id = N'eu-west-1')
            INSERT INTO dbo.data_regions (region_id, provider, location, status, residency_label, is_default)
            VALUES (N'eu-west-1', N'storyforge', N'eu-west-1', N'active', N'eu', 0);
            """,
        ]);

    public static CronusFlowSqlServerSchemaManifest CreateManifest() =>
        new(ModuleName, SchemaVersion);

    public static PlatformDbContext CreateDbContext(PlatformSqlServerProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var builder = new DbContextOptionsBuilder<PlatformDbContext>();
        CronusFlowDbContextOptions.Apply(builder, provider);
        return new PlatformDbContext(builder.Options);
    }

    public static PlatformDbContext CreateDbContext(CronusFlowSqlServerOptions options) =>
        CreateDbContext(new PlatformSqlServerProvider(options));

    public static CronusFlowModuleSchemaDescriptor CreateDescriptor(PlatformSqlServerProvider provider)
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
            CreateDescriptor(new PlatformSqlServerProvider(options)),
            Definition,
            CreateManifest(),
            cancellationToken);

    public static Task<CronusFlowSchemaValidation> ValidateCurrentSchemaAsync(
        CronusFlowSqlServerOptions options,
        CancellationToken cancellationToken) =>
        CronusFlowSqlServerModuleHost.ValidateCurrentSchemaAsync(
            options,
            CreateDescriptor(new PlatformSqlServerProvider(options)),
            cancellationToken);

    public static Task ProvisionRolesAsync(
        CronusFlowSqlServerOptions options,
        CancellationToken cancellationToken) =>
        CronusFlowSqlServerModuleHost.ProvisionRolesAsync(
            options,
            CreateDescriptor(new PlatformSqlServerProvider(options)),
            Definition,
            cancellationToken);

    public static Task<CronusFlowSqlServerUpgradeResult> UpgradeAsync(
        CronusFlowSqlServerOptions options,
        ICronusFlowSqlServerUpgradeSnapshotProvider snapshotProvider,
        CancellationToken cancellationToken) =>
        CronusFlowSqlServerModuleHost.UpgradeAsync(
            options,
            CreateDescriptor(new PlatformSqlServerProvider(options)),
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
            CreateDescriptor(new PlatformSqlServerProvider(options)),
            Definition,
            CreateManifest(),
            environment,
            cancellationToken);
}
