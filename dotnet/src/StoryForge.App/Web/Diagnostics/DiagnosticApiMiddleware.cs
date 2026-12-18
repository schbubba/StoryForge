using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StoryForge.App.Security;
using StoryForge.App.Web.Settings;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Diagnostics;

namespace StoryForge.App.Web.Diagnostics;

/// <summary>
/// Records one owned occurrence for an unhandled host API exception and
/// answers with an RFC 9457 problem document. Expected 4xx outcomes are
/// handled by the endpoints and never reach this middleware as exceptions.
/// </summary>
internal static class DiagnosticApiMiddleware
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void UseHostDiagnostics(WebApplication app, WorkflowRunStore store)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(store);

        app.Use(async (context, next) =>
        {
            try
            {
                await next(context).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (
                context.RequestAborted.IsCancellationRequested)
            {
                // A client cancellation is not a host fault.
            }
            catch (BadHttpRequestException exception)
            {
                if (context.Response.HasStarted)
                {
                    throw;
                }

                context.Response.Clear();
                context.Response.StatusCode = exception.StatusCode;
                context.Response.ContentType = "application/json; charset=utf-8";
                await context.Response
                    .WriteAsync(
                        JsonSerializer.Serialize(
                            new Workflows.WorkflowErrorResponseDto(
                                "The request body is invalid.",
                                [],
                                "request.invalid",
                                HostTraceContext.Current ?? context.TraceIdentifier),
                            Json),
                        context.RequestAborted)
                    .ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                var traceId = HostTraceContext.Current
                    ?? context.TraceIdentifier;
                var logger = context.RequestServices
                    .GetService<ILoggerFactory>()?
                    .CreateLogger("StoryForge.Host.Diagnostics");
                Record(store, logger, exception, traceId);
                if (context.Response.HasStarted)
                {
                    throw;
                }

                context.Response.Clear();
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                context.Response.ContentType = "application/problem+json; charset=utf-8";
                await context.Response
                    .WriteAsync(
                        JsonSerializer.Serialize(
                            new ProblemDetailsResponseDto(
                                "https://storyforge.local/problems/host-unhandled-exception",
                                "Internal server error",
                                StatusCodes.Status500InternalServerError,
                                "host.unhandled-exception",
                                "The host could not complete the request.",
                                traceId,
                                []),
                            Json),
                        context.RequestAborted)
                    .ConfigureAwait(false);
            }
        });
    }

    private static void Record(
        WorkflowRunStore store,
        ILogger? logger,
        Exception exception,
        string traceId)
    {
        ErrorOccurrence? occurrence = null;
        try
        {
            var diagnosticEvent = DiagnosticFactory.CreateEvent(
                DiagnosticSeverity.Error,
                DiagnosticCategory.Host,
                DiagnosticSourceBoundary.HostApi,
                "api.request",
                "Unhandled exception while handling an API request.",
                code: "host.unhandled-exception",
                errorFamily: exception.GetType().Name,
                httpStatus: StatusCodes.Status500InternalServerError,
                traceId: traceId,
                requestId: traceId,
                details: new Dictionary<string, object?>
                {
                    ["http_status"] = StatusCodes.Status500InternalServerError,
                    ["error_family"] = exception.GetType().Name,
                },
                exceptionType: exception.GetType().Name,
                exceptionStack: exception.ToString());
            occurrence = diagnosticEvent.ToOccurrence(
                errorFamily: exception.GetType().Name,
                httpStatus: StatusCodes.Status500InternalServerError);
            store.InsertDiagnosticOccurrence(occurrence);
        }
        catch (Exception)
        {
            // A diagnostic write failure must not replace the API fault.
        }

        try
        {
            logger?.LogError(
                exception,
                "Unhandled host API exception; occurrence {OccurrenceId} trace {TraceId}.",
                occurrence?.OccurrenceId ?? "none",
                traceId);
        }
        catch (Exception)
        {
            // Logging must not break the response.
        }
    }
}
