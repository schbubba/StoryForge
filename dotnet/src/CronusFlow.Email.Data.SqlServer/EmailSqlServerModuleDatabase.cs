using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using CronusFlow.Data;
using CronusFlow.Data.SqlServer;
using CronusFlow.Email.Data;

namespace CronusFlow.Email.Data.SqlServer;

public sealed class EmailSqlServerProvider : CronusFlowSqlServerProvider
{
    public EmailSqlServerProvider(CronusFlowSqlServerOptions options)
        : base(options)
    {
    }

    protected override void ConfigureModelCustomizer(DbContextOptionsBuilder builder) =>
        builder.ReplaceService<IModelCustomizer, EmailSqlServerModelCustomizer>();
}

internal sealed class EmailSqlServerModelCustomizer : CronusFlowSqlServerModelCustomizer
{
    private const string NameCollation = "Latin1_General_100_CI_AS";

    public EmailSqlServerModelCustomizer(ModelCustomizerDependencies dependencies)
        : base(dependencies)
    {
    }

    protected override IReadOnlyDictionary<string, string> GetCollationOverrides() =>
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["email_connections.name"] = NameCollation,
            ["email_inbound_bindings.name"] = NameCollation,
        };

    protected override void CustomizeModuleModel(ModelBuilder modelBuilder, IMutableModel model)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ArgumentNullException.ThrowIfNull(model);
        var entityByTable = model.GetEntityTypes()
            .Where(entityType => entityType.GetTableName() is not null)
            .GroupBy(entityType => entityType.GetTableName()!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        modelBuilder.Entity(entityByTable["email_connections"].ClrType)
            .HasIndex("OrganizationId", "Name")
            .HasDatabaseName("email_connections_org_name")
            .IsUnique();
        modelBuilder.Entity(entityByTable["email_inbound_bindings"].ClrType)
            .HasIndex("OrganizationId", "Name")
            .HasDatabaseName("email_inbound_bindings_uniq_collate_1")
            .IsUnique();

        // The provider-message identity index is too wide on SQL Server
        // (nvarchar(512) plus four other columns). Index a bounded deterministic
        // hash instead; the full provider message id remains on the row.
        var receipts = entityByTable["email_inbound_receipts"];
        var oldIdentity = receipts.GetIndexes().SingleOrDefault(index =>
            index.GetDatabaseName() == "email_inbound_receipts_identity");
        if (oldIdentity is not null)
        {
            receipts.RemoveIndex(oldIdentity);
        }

        modelBuilder.Entity(receipts.ClrType)
            .Property<byte[]>("ProviderMessageIdHash")
            .HasColumnName("provider_message_id_hash")
            .HasMaxLength(32)
            .HasColumnType("varbinary(32)")
            .HasComputedColumnSql(
                "CONVERT(varbinary(32), HASHBYTES('SHA2_256', CONVERT(varbinary(max), [provider_message_id])))",
                stored: true);
        modelBuilder.Entity(receipts.ClrType)
            .HasIndex("OrganizationId", "ConnectionId", "MailboxKey", "ProviderMessageIdHash", "ReceivedAt")
            .HasDatabaseName("email_inbound_receipts_identity")
            .IsDescending(false, false, false, false, true);
    }
}

/// <summary>Host-owned SQL Server Email schema path.</summary>
public static class EmailSqlServerModuleDatabase
{
    public const string ModuleName = EmailModuleDatabase.ModuleName;
    public const int SchemaVersion = EmailModuleDatabase.SchemaVersion;

    public static bool IsHostedEnabled(Func<string, string?>? environment = null) =>
        CronusFlowHostedModuleFlags.IsEnabled(ModuleName, environment);

    public static readonly CronusFlowSqlServerSchemaDefinition Definition = new(
        ModuleName,
        tenantScoped: true,
        collationOverrides: new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["email_connections.name"] = "Latin1_General_100_CI_AS",
            ["email_inbound_bindings.name"] = "Latin1_General_100_CI_AS",
        });

    public static CronusFlowSqlServerSchemaManifest CreateManifest() =>
        new(ModuleName, SchemaVersion);

    public static EmailDbContext CreateDbContext(EmailSqlServerProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var builder = new DbContextOptionsBuilder<EmailDbContext>();
        CronusFlowDbContextOptions.Apply(builder, provider);
        return new EmailDbContext(builder.Options);
    }

    public static EmailDbContext CreateDbContext(CronusFlowSqlServerOptions options) =>
        CreateDbContext(new EmailSqlServerProvider(options));

    public static CronusFlowModuleSchemaDescriptor CreateDescriptor(EmailSqlServerProvider provider)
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
            CreateDescriptor(new EmailSqlServerProvider(options)),
            Definition,
            CreateManifest(),
            cancellationToken);

    public static Task<CronusFlowSchemaValidation> ValidateCurrentSchemaAsync(
        CronusFlowSqlServerOptions options,
        CancellationToken cancellationToken) =>
        CronusFlowSqlServerModuleHost.ValidateCurrentSchemaAsync(
            options,
            CreateDescriptor(new EmailSqlServerProvider(options)),
            cancellationToken);

    public static Task ProvisionRolesAsync(
        CronusFlowSqlServerOptions options,
        CancellationToken cancellationToken) =>
        CronusFlowSqlServerModuleHost.ProvisionRolesAsync(
            options,
            CreateDescriptor(new EmailSqlServerProvider(options)),
            Definition,
            cancellationToken);

    public static Task<CronusFlowSqlServerUpgradeResult> UpgradeAsync(
        CronusFlowSqlServerOptions options,
        ICronusFlowSqlServerUpgradeSnapshotProvider snapshotProvider,
        CancellationToken cancellationToken) =>
        CronusFlowSqlServerModuleHost.UpgradeAsync(
            options,
            CreateDescriptor(new EmailSqlServerProvider(options)),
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
            CreateDescriptor(new EmailSqlServerProvider(options)),
            Definition,
            CreateManifest(),
            environment,
            cancellationToken);
}
