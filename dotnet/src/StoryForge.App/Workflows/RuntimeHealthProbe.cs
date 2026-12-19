using System.Net.Http.Headers;
using System.Text.Json;
using InferencePlatform.Contracts;

namespace StoryForge.App.Workflows;

/// <summary>The result of one runtime health probe, safe to show to the operator.</summary>
internal sealed record RuntimeHealthProbeResult(
    bool Healthy,
    int? StatusCode,
    string State,
    string? Detail,
    bool Compatible = true,
    string? RuntimeVersion = null,
    string? ContractVersion = null,
    string? CatalogHash = null,
    string? WorkflowStepContractVersion = null);

/// <summary>
/// Version pairing rules for the host and the Python workflow runtime. The
/// runtime reports these values in <c>/v1/health</c>.
/// </summary>
internal static class WorkflowRuntimeContract
{
    /// <summary>The workflow step schema version the host sends.</summary>
    public const string ExpectedStepContractVersion = "1.1.0";

    /// <summary>The health detail key that carries the step contract version.</summary>
    public const string StepContractDetailKey = "workflow_step_contract_version";

    public static bool IsStepContractCompatible(string? value)
    {
        if (!Version.TryParse(value, out var runtime))
        {
            return false;
        }

        return Version.TryParse(ExpectedStepContractVersion, out var expected)
            && runtime.Major == expected.Major
            && runtime >= expected;
    }
}

/// <summary>
/// One shared health probe for the runtime. The runtime serves health only at
/// <c>/v1/health</c>; the CLI, bundle and readiness routes must agree.
/// </summary>
internal static class RuntimeHealthProbe
{
    public const string HealthPath = "/v1/health";

    public static async Task<RuntimeHealthProbeResult> ProbeAsync(
        Uri baseAddress,
        string? bearerToken,
        HttpClient client,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseAddress);
        ArgumentNullException.ThrowIfNull(client);

        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                new Uri(baseAddress, HealthPath));
            if (!string.IsNullOrWhiteSpace(bearerToken))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue(
                    "Bearer",
                    bearerToken);
            }

            using var response = await client
                .SendAsync(request, cancellationToken)
                .ConfigureAwait(false);
            var code = (int)response.StatusCode;
            var body = await response.Content
                .ReadAsStringAsync(cancellationToken)
                .ConfigureAwait(false);
            if (code >= 400)
            {
                RuntimeHealthFields? errorFields = null;
                try
                {
                    using var errorDocument = JsonDocument.Parse(body);
                    var parsed = ReadFields(errorDocument.RootElement);
                    if (parsed.ContractVersion is not null
                        || parsed.CatalogHash is not null
                        || parsed.WorkflowStepContractVersion is not null)
                    {
                        errorFields = parsed;
                    }
                }
                catch (JsonException)
                {
                }

                if (errorFields is not null)
                {
                    var errorProblems = CompatibilityProblems(errorFields);
                    if (errorProblems.Count > 0)
                    {
                        return new RuntimeHealthProbeResult(
                            false,
                            code,
                            "incompatible",
                            string.Join("; ", errorProblems),
                            Compatible: false,
                            errorFields.Version,
                            errorFields.ContractVersion,
                            errorFields.CatalogHash,
                            errorFields.WorkflowStepContractVersion);
                    }
                }

                return new RuntimeHealthProbeResult(
                    false,
                    code,
                    $"reachable ({code})",
                    "the health route refused the request; check the token");
            }

            RuntimeHealthFields fields;
            try
            {
                using var document = JsonDocument.Parse(body);
                fields = ReadFields(document.RootElement);
            }
            catch (JsonException)
            {
                return new RuntimeHealthProbeResult(
                    true,
                    code,
                    "incompatible",
                    "the runtime health response is not valid JSON",
                    Compatible: false);
            }

            var problems = CompatibilityProblems(fields);
            if (problems.Count > 0)
            {
                return new RuntimeHealthProbeResult(
                    true,
                    code,
                    "incompatible",
                    string.Join("; ", problems),
                    Compatible: false,
                    fields.Version,
                    fields.ContractVersion,
                    fields.CatalogHash,
                    fields.WorkflowStepContractVersion);
            }

            return new RuntimeHealthProbeResult(
                true,
                code,
                $"ok ({code})",
                null,
                Compatible: true,
                fields.Version,
                fields.ContractVersion,
                fields.CatalogHash,
                fields.WorkflowStepContractVersion);
        }
        catch (OperationCanceledException)
        {
            return new RuntimeHealthProbeResult(false, null, "unreachable", "timeout");
        }
        catch (Exception exception) when (
            exception is HttpRequestException
            or InvalidOperationException)
        {
            return new RuntimeHealthProbeResult(
                false,
                null,
                "unreachable",
                TerminalText.Sanitize(exception.Message, singleLine: true));
        }
    }

    private sealed record RuntimeHealthFields(
        string? Version,
        string? ContractVersion,
        string? CatalogHash,
        string? WorkflowStepContractVersion);

    private static RuntimeHealthFields ReadFields(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return new RuntimeHealthFields(null, null, null, null);
        }

        string? ReadString(JsonElement element, string name) =>
            element.TryGetProperty(name, out var property)
                && property.ValueKind == JsonValueKind.String
                ? property.GetString()
                : null;

        string? stepContract = null;
        if (root.TryGetProperty("details", out var details)
            && details.ValueKind == JsonValueKind.Object)
        {
            stepContract = ReadString(details, WorkflowRuntimeContract.StepContractDetailKey);
        }

        return new RuntimeHealthFields(
            ReadString(root, "version"),
            ReadString(root, "contract_version"),
            ReadString(root, "catalog_hash"),
            stepContract);
    }

    private static List<string> CompatibilityProblems(RuntimeHealthFields fields)
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(fields.ContractVersion))
        {
            problems.Add(
                $"the runtime did not report a wire contract version; host requires {InferenceContract.Version}");
        }
        else if (!string.Equals(
                     fields.ContractVersion,
                     InferenceContract.Version,
                     StringComparison.Ordinal))
        {
            problems.Add(
                $"the host requires wire contract {InferenceContract.Version}, "
                + $"but the runtime reported {fields.ContractVersion}");
        }

        if (string.IsNullOrWhiteSpace(fields.CatalogHash))
        {
            problems.Add("the runtime did not report a catalog hash");
        }

        var expectedStep = WorkflowRuntimeContract.ExpectedStepContractVersion;
        if (string.IsNullOrWhiteSpace(fields.WorkflowStepContractVersion))
        {
            problems.Add(
                $"the runtime did not report a workflow step contract version; "
                + $"host requires {expectedStep}");
        }
        else if (!WorkflowRuntimeContract.IsStepContractCompatible(
                     fields.WorkflowStepContractVersion))
        {
            problems.Add(
                $"the host requires workflow step contract {expectedStep} (1.x), "
                + $"but the runtime reported {fields.WorkflowStepContractVersion}");
        }

        return problems;
    }
}
