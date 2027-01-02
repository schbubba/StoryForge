using Microsoft.Data.SqlClient;

namespace CronusFlow.Data.SqlServer;

/// <summary>
/// Sets and clears the SQL Server SESSION_CONTEXT used by module RLS. Context
/// is set inside a transaction before any query and cleared before the
/// connection returns to the pool.
/// </summary>
public static class CronusFlowSqlServerTenantContext
{
    public const string OrganizationKey = "organization_id";
    public const string ActorKey = "actor_user_id";
    public const string AccountKey = "account_id";
    public const string PrincipalKey = "principal_id";
    public const string RequestKey = "request_id";
    public const string JobKey = "job_id";
    public const string SupportGrantKey = "support_grant_id";

    private static readonly string[] Keys =
    [
        OrganizationKey,
        ActorKey,
        AccountKey,
        PrincipalKey,
        RequestKey,
        JobKey,
        SupportGrantKey,
    ];

    public static async Task SetAsync(
        SqlConnection connection,
        CronusFlowSqlServerTenantScope scope,
        CancellationToken cancellationToken = default,
        SqlTransaction? transaction = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var verified = CronusFlowSqlServerTenantScope.RequireVerified(scope, clientSuppliedOrganizationId: null);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            EXEC sp_set_session_context @key = N'organization_id', @value = @organization_id, @read_only = 0;
            EXEC sp_set_session_context @key = N'actor_user_id', @value = @actor_user_id, @read_only = 0;
            EXEC sp_set_session_context @key = N'account_id', @value = @account_id, @read_only = 0;
            EXEC sp_set_session_context @key = N'principal_id', @value = @principal_id, @read_only = 0;
            EXEC sp_set_session_context @key = N'request_id', @value = @request_id, @read_only = 0;
            EXEC sp_set_session_context @key = N'job_id', @value = @job_id, @read_only = 0;
            EXEC sp_set_session_context @key = N'support_grant_id', @value = @support_grant_id, @read_only = 0;
            """;
        command.Parameters.AddWithValue("@organization_id", verified.OrganizationId);
        command.Parameters.AddWithValue("@actor_user_id", (object?)verified.ActorUserId ?? DBNull.Value);
        command.Parameters.AddWithValue("@account_id", (object?)verified.AccountId ?? DBNull.Value);
        command.Parameters.AddWithValue("@principal_id", (object?)verified.PrincipalId ?? DBNull.Value);
        command.Parameters.AddWithValue("@request_id", (object?)verified.RequestId ?? DBNull.Value);
        command.Parameters.AddWithValue("@job_id", (object?)verified.JobId ?? DBNull.Value);
        command.Parameters.AddWithValue("@support_grant_id", (object?)verified.SupportGrantId ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task ClearAsync(
        SqlConnection connection,
        CancellationToken cancellationToken = default,
        SqlTransaction? transaction = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = string.Join(
            "\n",
            Keys.Select(key =>
                $"EXEC sp_set_session_context @key = N'{key}', @value = NULL, @read_only = 0;"));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
