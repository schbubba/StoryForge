using CronusFlow.Data;
using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Data.SqlServer;

/// <summary>
/// Shared host-facing bootstrap for optional module SQL Server providers.
/// Each module keeps its own descriptor, definition and manifest while all
/// runner wiring and the default-off feature gate live here.
/// </summary>
public static class CronusFlowSqlServerModuleHost
{
    public static Task<CronusFlowSchemaInitializationResult> InitializeAsync(
        CronusFlowSqlServerOptions options,
        CronusFlowModuleSchemaDescriptor descriptor,
        CronusFlowSqlServerSchemaDefinition definition,
        CronusFlowSqlServerSchemaManifest manifest,
        CancellationToken cancellationToken) =>
        CronusFlowSqlServerSchemaRunner.InitializeAsync(
            options,
            descriptor,
            definition,
            manifest,
            cancellationToken);

    public static async Task<CronusFlowSchemaValidation> ValidateCurrentSchemaAsync(
        CronusFlowSqlServerOptions options,
        CronusFlowModuleSchemaDescriptor descriptor,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(descriptor);
        using var context = descriptor.CreateContext(string.Empty);
        await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await descriptor.ValidateSchemaAsync(context, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            await context.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    public static Task ProvisionRolesAsync(
        CronusFlowSqlServerOptions options,
        CronusFlowModuleSchemaDescriptor descriptor,
        CronusFlowSqlServerSchemaDefinition definition,
        CancellationToken cancellationToken) =>
        CronusFlowSqlServerSchemaRunner.ProvisionRolesAsync(
            options,
            descriptor,
            definition,
            cancellationToken);

    public static Task<CronusFlowSqlServerUpgradeResult> UpgradeAsync(
        CronusFlowSqlServerOptions options,
        CronusFlowModuleSchemaDescriptor descriptor,
        CronusFlowSqlServerSchemaDefinition definition,
        CronusFlowSqlServerSchemaManifest manifest,
        ICronusFlowSqlServerUpgradeSnapshotProvider snapshotProvider,
        CancellationToken cancellationToken) =>
        CronusFlowSqlServerSchemaUpgradeRunner.UpgradeAsync(
            options,
            descriptor,
            definition,
            manifest,
            snapshotProvider,
            cancellationToken);

    public static Task ValidateStartupAsync(
        string moduleName,
        CronusFlowSqlServerOptions options,
        CronusFlowModuleSchemaDescriptor descriptor,
        CronusFlowSqlServerSchemaDefinition definition,
        CronusFlowSqlServerSchemaManifest manifest,
        Func<string, string?>? environment,
        CancellationToken cancellationToken)
    {
        CronusFlowHostedModuleFlags.EnsureEnabled(moduleName, environment);
        return CronusFlowSqlServerSchemaUpgradeRunner.ValidateStartupAsync(
            options,
            descriptor,
            definition,
            manifest,
            cancellationToken);
    }
}
