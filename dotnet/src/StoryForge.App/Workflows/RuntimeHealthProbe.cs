using System.Net.Http.Headers;

namespace StoryForge.App.Workflows;

/// <summary>The result of one runtime health probe, safe to show to the operator.</summary>
internal sealed record RuntimeHealthProbeResult(
    bool Healthy,
    int? StatusCode,
    string State,
    string? Detail);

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
            return code < 400
                ? new RuntimeHealthProbeResult(true, code, $"ok ({code})", null)
                : new RuntimeHealthProbeResult(
                    false,
                    code,
                    $"reachable ({code})",
                    "the health route refused the request; check the token");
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
}
