namespace StoryForge.Core.Diagnostics;

/// <summary>Initial stable diagnostic codes. Unknown codes stay valid as strings.</summary>
public static class DiagnosticCodeRegistry
{
    private static readonly IReadOnlyDictionary<string, DiagnosticCategory> Codes =
        new Dictionary<string, DiagnosticCategory>(StringComparer.Ordinal)
        {
            ["configuration.credential-both-sources"] = DiagnosticCategory.Configuration,
            ["configuration.credential-deprecated"] = DiagnosticCategory.Configuration,
            ["configuration.database-disabled"] = DiagnosticCategory.Configuration,
            ["configuration.invalid"] = DiagnosticCategory.Configuration,
            ["configuration.migration-warning"] = DiagnosticCategory.Configuration,
            ["host.background-failure"] = DiagnosticCategory.Host,
            ["host.lease-renewal-failed"] = DiagnosticCategory.Host,
            ["host.resume-loop-failed"] = DiagnosticCategory.Host,
            ["host.runtime-invalid-response"] = DiagnosticCategory.Inference,
            ["host.runtime-timeout"] = DiagnosticCategory.Inference,
            ["host.runtime-unreachable"] = DiagnosticCategory.Inference,
            ["host.unhandled-exception"] = DiagnosticCategory.Host,
            ["inference.provider-timeout"] = DiagnosticCategory.Inference,
            ["integration.catalog-load-failed"] = DiagnosticCategory.Integration,
            ["integration.override-contains-shipped"] = DiagnosticCategory.Integration,
            ["integration.override-missing"] = DiagnosticCategory.Integration,
            ["integration.override-path-invalid"] = DiagnosticCategory.Integration,
            ["integration.verification-failed"] = DiagnosticCategory.Integration,
            ["provider.authentication-failed"] = DiagnosticCategory.Provider,
            ["provider.execution-failed"] = DiagnosticCategory.Provider,
            ["provider.health-degraded"] = DiagnosticCategory.Provider,
            ["provider.protocol-error"] = DiagnosticCategory.Provider,
            ["provider.rate-limited"] = DiagnosticCategory.Provider,
            ["provider.resource-exhausted"] = DiagnosticCategory.Provider,
            ["provider.timeout"] = DiagnosticCategory.Provider,
            ["provider.unavailable"] = DiagnosticCategory.Provider,
            ["runtime.invalid-request"] = DiagnosticCategory.Runtime,
            ["runtime.log-write-failed"] = DiagnosticCategory.Runtime,
            ["runtime.retention-cleanup-failed"] = DiagnosticCategory.Runtime,
            ["runtime.unhandled-exception"] = DiagnosticCategory.Runtime,
            ["storage.write-failed"] = DiagnosticCategory.Storage,
            ["validation.input-invalid"] = DiagnosticCategory.Validation,
            ["workflow.connection-authorization-failed"] = DiagnosticCategory.Workflow,
            ["workflow.connection-authorization-mismatch"] = DiagnosticCategory.Workflow,
            ["workflow.connection-authorizer-missing"] = DiagnosticCategory.Workflow,
            ["workflow.connection-binding-missing"] = DiagnosticCategory.Workflow,
            ["workflow.evaluation-failed"] = DiagnosticCategory.Workflow,
            ["workflow.provider-retry"] = DiagnosticCategory.Workflow,
            ["workflow.step-failed"] = DiagnosticCategory.Workflow,
            ["workflow.step-timeout"] = DiagnosticCategory.Workflow,
        };

    public static IReadOnlyDictionary<string, DiagnosticCategory> All => Codes;

    public static bool TryGetCategory(string code, out DiagnosticCategory category) =>
        Codes.TryGetValue(code, out category);

    public static bool IsKnown(string code) => Codes.ContainsKey(code);
}
