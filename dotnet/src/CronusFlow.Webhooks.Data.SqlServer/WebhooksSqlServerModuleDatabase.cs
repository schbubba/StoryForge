using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using CronusFlow.Data;
using CronusFlow.Data.SqlServer;
using CronusFlow.Webhooks.Data;

namespace CronusFlow.Webhooks.Data.SqlServer;

public sealed class WebhooksSqlServerProvider : CronusFlowSqlServerProvider
{
    public WebhooksSqlServerProvider(CronusFlowSqlServerOptions options)
        : base(options)
    {
    }

    protected override void ConfigureModelCustomizer(DbContextOptionsBuilder builder) =>
        builder.ReplaceService<IModelCustomizer, WebhooksSqlServerModelCustomizer>();
}

internal sealed class WebhooksSqlServerModelCustomizer : CronusFlowSqlServerModelCustomizer
{
    private const string NameCollation = "Latin1_General_100_CI_AS";

    public WebhooksSqlServerModelCustomizer(ModelCustomizerDependencies dependencies)
        : base(dependencies)
    {
    }

    protected override IReadOnlyDictionary<string, string> GetCollationOverrides() =>
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["webhook_inbound_endpoints.name"] = NameCollation,
            ["webhook_subscriptions.name"] = NameCollation,
        };

    protected override void CustomizeModuleModel(ModelBuilder modelBuilder, IMutableModel model)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ArgumentNullException.ThrowIfNull(model);
        var entityByTable = model.GetEntityTypes()
            .Where(entityType => entityType.GetTableName() is not null)
            .GroupBy(entityType => entityType.GetTableName()!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        modelBuilder.Entity(entityByTable["webhook_inbound_endpoints"].ClrType)
            .HasIndex("OrganizationId", "Name")
            .HasDatabaseName("webhook_inbound_endpoints_org_name")
            .IsUnique()
            .HasFilter("status <> 'deleted'");
        modelBuilder.Entity(entityByTable["webhook_subscriptions"].ClrType)
            .HasIndex("OrganizationId", "Name")
            .HasDatabaseName("webhook_subscriptions_org_name")
            .IsUnique()
            .HasFilter("status <> 'deleted'");
    }
}

/// <summary>Host-owned SQL Server Webhooks schema path.</summary>
public static class WebhooksSqlServerModuleDatabase
{
    public const string ModuleName = WebhooksModuleDatabase.ModuleName;
    public const int SchemaVersion = WebhooksModuleDatabase.SchemaVersion;

    public static bool IsHostedEnabled(Func<string, string?>? environment = null) =>
        CronusFlowHostedModuleFlags.IsEnabled(ModuleName, environment);

    public static readonly CronusFlowSqlServerSchemaDefinition Definition = new(
        ModuleName,
        tenantScoped: true,
        collationOverrides: new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["webhook_inbound_endpoints.name"] = "Latin1_General_100_CI_AS",
            ["webhook_subscriptions.name"] = "Latin1_General_100_CI_AS",
        });

    public static CronusFlowSqlServerSchemaManifest CreateManifest() =>
        new(ModuleName, SchemaVersion);

    public static WebhooksDbContext CreateDbContext(WebhooksSqlServerProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var builder = new DbContextOptionsBuilder<WebhooksDbContext>();
        CronusFlowDbContextOptions.Apply(builder, provider);
        return new WebhooksDbContext(builder.Options);
    }

    public static WebhooksDbContext CreateDbContext(CronusFlowSqlServerOptions options) =>
        CreateDbContext(new WebhooksSqlServerProvider(options));

    public static CronusFlowModuleSchemaDescriptor CreateDescriptor(WebhooksSqlServerProvider provider)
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
            CreateDescriptor(new WebhooksSqlServerProvider(options)),
            Definition,
            CreateManifest(),
            cancellationToken);

    public static Task<CronusFlowSchemaValidation> ValidateCurrentSchemaAsync(
        CronusFlowSqlServerOptions options,
        CancellationToken cancellationToken) =>
        CronusFlowSqlServerModuleHost.ValidateCurrentSchemaAsync(
            options,
            CreateDescriptor(new WebhooksSqlServerProvider(options)),
            cancellationToken);

    public static Task ProvisionRolesAsync(
        CronusFlowSqlServerOptions options,
        CancellationToken cancellationToken) =>
        CronusFlowSqlServerModuleHost.ProvisionRolesAsync(
            options,
            CreateDescriptor(new WebhooksSqlServerProvider(options)),
            Definition,
            cancellationToken);

    public static Task<CronusFlowSqlServerUpgradeResult> UpgradeAsync(
        CronusFlowSqlServerOptions options,
        ICronusFlowSqlServerUpgradeSnapshotProvider snapshotProvider,
        CancellationToken cancellationToken) =>
        CronusFlowSqlServerModuleHost.UpgradeAsync(
            options,
            CreateDescriptor(new WebhooksSqlServerProvider(options)),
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
            CreateDescriptor(new WebhooksSqlServerProvider(options)),
            Definition,
            CreateManifest(),
            environment,
            cancellationToken);
}
