using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Audit;
using StoryForge.Operations;

namespace StoryForge.App.Web.Operations;

internal static partial class OperationsEndpoints
{
    private static void MapIntegrationInbound(
        RouteGroupBuilder group,
        OperationsStore store,
        OperationsIntegrationService integrationService)
    {
        group.MapPost("/integrations/inbound/{endpointId}",
            async (string endpointId, HttpContext context) =>
        {
            var endpoint = store.FindInboundEndpoint(endpointId);
            if (endpoint is null)
            {
                return OperationsProblems.NotFound(context, "integration_endpoint", endpointId);
            }

            var (body, tooLarge) = await ReadLimitedBodyAsync(context, endpoint.MaxBodyBytes);
            var headers = context.Request.Headers
                .ToDictionary(
                    pair => pair.Key,
                    pair => pair.Value.ToString(),
                    StringComparer.OrdinalIgnoreCase);
            try
            {
                var result = await integrationService.ProcessInboundAsync(
                    endpoint, headers, body, tooLarge, context.RequestAborted);
                if (result.Accepted)
                {
                    return OperationsEndpointSupport.Json(new
                    {
                        accepted = true,
                        duplicate = result.Duplicate,
                        receiptId = result.ReceiptId,
                    }, result.Duplicate ? StatusCodes.Status200OK : StatusCodes.Status202Accepted);
                }

                var status = result.ReasonCode switch
                {
                    "payload.too_large" => StatusCodes.Status413PayloadTooLarge,
                    "rate.limited" => StatusCodes.Status429TooManyRequests,
                    "signature.invalid" or "secret.unavailable" =>
                        StatusCodes.Status401Unauthorized,
                    "grant.required" or "endpoint.disabled" or "connection.disabled" =>
                        StatusCodes.Status403Forbidden,
                    "adapter.unavailable" or "adapter.error" =>
                        StatusCodes.Status503ServiceUnavailable,
                    _ => StatusCodes.Status400BadRequest,
                };
                return OperationsProblems.Create(
                    context,
                    status,
                    "integration.event.rejected",
                    "Inbound event rejected",
                    "The inbound event was rejected.");
            }
            catch (AuditUnavailableException)
            {
                return OperationsProblems.Create(
                    context,
                    StatusCodes.Status503ServiceUnavailable,
                    "operations.audit-unavailable",
                    "Audit unavailable",
                    "The mandatory integration audit event cannot be recorded.");
            }
        });
    }

    private static async Task<(byte[] Body, bool TooLarge)> ReadLimitedBodyAsync(
        HttpContext context,
        int maxBytes)
    {
        if (context.Request.ContentLength is > 0 and var length && length > maxBytes)
        {
            return ([], true);
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        while (true)
        {
            var read = await context.Request.Body.ReadAsync(
                chunk, context.RequestAborted);
            if (read == 0)
            {
                break;
            }

            if (buffer.Length + read > maxBytes)
            {
                return ([], true);
            }

            buffer.Write(chunk, 0, read);
        }

        return (buffer.ToArray(), false);
    }
}
