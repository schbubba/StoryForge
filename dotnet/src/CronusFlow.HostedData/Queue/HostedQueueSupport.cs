using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace CronusFlow.HostedData.Queue;

public static class HostedJobStates
{
    public const string Queued = "queued";
    public const string Leased = "leased";
    public const string Retrying = "retrying";
    public const string Completed = "completed";
    public const string Failed = "failed";
    public const string DeadLetter = "dead_letter";
    public const string Cancelled = "cancelled";

    public static readonly string[] Active = [Queued, Retrying];
    public static readonly string[] All =
    [
        Queued, Leased, Retrying, Completed, Failed, DeadLetter, Cancelled,
    ];
}

public sealed record HostedQueueMetrics(
    string Queue,
    int Queued,
    int Leased,
    int Retrying,
    int DeadLetter,
    int Failed,
    DateTimeOffset? OldestActiveAt);

/// <summary>Explicit server-owned scope for one claimed job.</summary>
public sealed record HostedJobScope(
    string? OrganizationId,
    bool Trusted,
    string JobId,
    string Queue)
{
    public static HostedJobScope FromJob(HostedJobRecord job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return HostedJobQueueValidation.ValidateScope(job.OrganizationId, job.Trusted)
            is var validated
            ? new HostedJobScope(validated.OrganizationId, validated.Trusted, job.JobId, job.Queue)
            : throw new HostedDataException("The job scope is not valid.", "job_scope_invalid");
    }
}

internal static class HostedJobQueueValidation
{
    private static readonly Regex SafeId = new(
        "^[A-Za-z0-9][A-Za-z0-9_.:@:-]{0,127}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex SafeShort = new(
        "^[A-Za-z0-9][A-Za-z0-9_.:-]{0,63}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public const int MaxPayloadLength = 1_048_576;

    public static string RequireId(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value) || !SafeId.IsMatch(value))
        {
            throw new HostedDataException(
                $"{name} must be a bounded safe identifier.",
                "job_scope_invalid");
        }

        return value;
    }

    public static string RequireName(string? value, string name, int maxLength = 64)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > maxLength
            || !SafeShort.IsMatch(value))
        {
            throw new HostedDataException(
                $"{name} must be a bounded safe identifier.",
                "job_validation_failed");
        }

        return value;
    }

    public static (string? OrganizationId, bool Trusted) ValidateScope(
        string? organizationId,
        bool trusted)
    {
        if (trusted)
        {
            if (organizationId is not null)
            {
                throw new HostedDataException(
                    "A trusted job must not carry a tenant organization id.",
                    "job_scope_invalid");
            }

            return (null, true);
        }

        if (string.IsNullOrWhiteSpace(organizationId))
        {
            throw new HostedDataException(
                "A tenant job requires a server-owned organization id.",
                "job_scope_missing");
        }

        return (RequireId(organizationId, nameof(organizationId)), false);
    }

    public static string? OptionalText(string? value, string name, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.Length > maxLength || trimmed.Any(char.IsControl))
        {
            throw new HostedDataException(
                $"{name} is too long or contains control characters.",
                "job_validation_failed");
        }

        return trimmed;
    }
}

/// <summary>Hosted worker feature flags. All loops stay disabled by default.</summary>
public static class HostedWorkerFlags
{
    public const string GlobalFlag = "CRONUSFLOW_HOSTED_WORKERS_ENABLED";

    public static readonly string[] LoopNames =
    [
        "run_resume",
        "operations_outbox",
        "webhooks_outbox",
        "webhooks_inbound",
        "email_outbox",
        "reporting_outbox",
        "calendar_sync",
        "organization_sync",
        "diagnostics_retention",
        "backup_schedule",
        "usage_snapshot",
    ];

    public static string VariableName(string loopName) =>
        $"CRONUSFLOW_HOSTED_WORKER_{Normalize(loopName).ToUpperInvariant()}_ENABLED";

    public static bool IsEnabled(string loopName, Func<string, string?>? environment = null)
    {
        var normalized = Normalize(loopName);
        if (!LoopNames.Contains(normalized, StringComparer.Ordinal))
        {
            return false;
        }

        var read = environment ?? Environment.GetEnvironmentVariable;
        var global = read(GlobalFlag)?.Trim();
        if (!string.Equals(global, "true", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(global, "1", StringComparison.Ordinal))
        {
            return false;
        }

        var value = read(VariableName(normalized))?.Trim();
        return string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "1", StringComparison.Ordinal);
    }

    public static void EnsureEnabled(string loopName, Func<string, string?>? environment = null)
    {
        if (!IsEnabled(loopName, environment))
        {
            throw new HostedDataException(
                $"Hosted worker '{loopName}' is disabled by feature flags.",
                "hosted_worker_disabled");
        }
    }

    private static string Normalize(string loopName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(loopName);
        return loopName.Trim().ToLowerInvariant();
    }
}

public sealed record HostedBackgroundLoop(
    string Name,
    string Queue,
    string JobType,
    string Description);

/// <summary>
/// Catalog of hosted background loops that move to shared leased workers.
/// Self-hosted mode does not register or start any of these loops.
/// </summary>
public static class HostedBackgroundLoopCatalog
{
    public static readonly IReadOnlyList<HostedBackgroundLoop> Loops =
    [
        new("run_resume", "runs", "run.resume", "Resume interrupted hosted workflow runs."),
        new("operations_outbox", "operations", "operations.outbox", "Dispatch the operations automation outbox."),
        new("webhooks_outbox", "webhooks-outbox", "webhooks.outbox", "Dispatch outbound webhook deliveries."),
        new("webhooks_inbound", "webhooks-inbound", "webhooks.inbound", "Dispatch accepted inbound webhook triggers."),
        new("email_outbox", "email", "email.outbox", "Dispatch email workflow outbox work."),
        new("reporting_outbox", "reporting", "reporting.outbox", "Dispatch report generation and audit outbox work."),
        new("calendar_sync", "calendar", "calendar.sync", "Run hosted calendar synchronization."),
        new("organization_sync", "organization", "organization.sync", "Run organization security bridge synchronization."),
        new("diagnostics_retention", "diagnostics", "diagnostics.retention", "Apply hosted diagnostics and retention cleanup."),
        new("backup_schedule", "backup", "backup.schedule", "Schedule hosted database backup snapshots."),
        new("usage_snapshot", "usage", "usage.snapshot", "Capture tenant usage and storage snapshots."),
    ];

    public static HostedBackgroundLoop Find(string name) =>
        Loops.SingleOrDefault(loop => string.Equals(loop.Name, name, StringComparison.Ordinal))
        ?? throw new HostedDataException(
            $"Hosted background loop '{name}' is not registered.",
            "hosted_loop_unknown");
}

internal static class HostedSqlConnectionHelpers
{
    public static async Task<SqlConnection> OpenAsync(Func<SqlConnection> factory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(factory);
        var connection = factory()
            ?? throw new HostedDataException("The SQL connection factory returned no connection.", "sql_connection_failed");
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public static async Task SetContextAsync(
        SqlConnection connection,
        string key,
        string? value,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "EXEC sp_set_session_context @key = @key, @value = @value, @read_only = 0;";
        command.Parameters.AddWithValue("@key", key);
        command.Parameters.AddWithValue("@value", (object?)value ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task ClearContextsAsync(
        SqlConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText =
            "EXEC sp_set_session_context @key = N'organization_id', @value = NULL, @read_only = 0;\n"
            + "EXEC sp_set_session_context @key = N'hosted_worker_trusted', @value = NULL, @read_only = 0;";
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
