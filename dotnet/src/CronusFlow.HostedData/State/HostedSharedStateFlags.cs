namespace CronusFlow.HostedData.State;

/// <summary>
/// Default-off feature flags for hosted shared-state paths. Self-hosted mode
/// never reads these flags and keeps its process-local stores unchanged.
/// </summary>
public static class HostedSharedStateFlags
{
    public const string Idempotency = "idempotency";
    public const string RateLimit = "rate_limit";
    public const string OAuthState = "oauth_state";
    public const string SchedulerLock = "scheduler_lock";
    public const string MergeEvent = "merge_event";
    public const string RuntimeAdmission = "runtime_admission";

    public static readonly string[] Features =
    [
        Idempotency,
        RateLimit,
        OAuthState,
        SchedulerLock,
        MergeEvent,
        RuntimeAdmission,
    ];

    public static string VariableName(string feature)
    {
        var normalized = Normalize(feature);
        if (!Features.Contains(normalized, StringComparer.Ordinal))
        {
            return "CRONUSFLOW_HOSTED_SHARED_STATE_UNKNOWN_ENABLED";
        }

        return $"CRONUSFLOW_HOSTED_SHARED_STATE_{normalized.ToUpperInvariant()}_ENABLED";
    }

    public static bool IsEnabled(string feature, Func<string, string?>? environment = null)
    {
        var normalized = Normalize(feature);
        if (!Features.Contains(normalized, StringComparer.Ordinal))
        {
            return false;
        }

        var value = (environment ?? Environment.GetEnvironmentVariable)(VariableName(normalized))?.Trim();
        return string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "1", StringComparison.Ordinal);
    }

    public static void EnsureEnabled(string feature, Func<string, string?>? environment = null)
    {
        if (!IsEnabled(feature, environment))
        {
            throw new HostedDataException(
                $"Hosted shared-state feature '{feature}' is disabled by feature flag {VariableName(feature)}.",
                "hosted_shared_state_disabled");
        }
    }

    private static string Normalize(string feature) =>
        (feature ?? string.Empty).Trim().ToLowerInvariant();
}
