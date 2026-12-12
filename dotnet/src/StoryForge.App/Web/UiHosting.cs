using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;

namespace StoryForge.App.Web;

/// <summary>
/// Serves a built UI at the root so the UI and the API share one origin.
/// </summary>
internal static class UiHosting
{
    /// <summary>
    /// The absolute UI directory when it contains <c>index.html</c>, otherwise
    /// null. A missing build leaves the host as an API-only server.
    /// </summary>
    public static string? Resolve(string uiDirectory)
    {
        var root = Path.GetFullPath(uiDirectory);
        return File.Exists(Path.Combine(root, "index.html")) ? root : null;
    }

    /// <summary>
    /// Serves files from <paramref name="uiRoot"/> and returns <c>index.html</c>
    /// for client-side routes. An unmatched API path stays a 404. A method other
    /// than GET or HEAD gets a 405. Call this after the request guard.
    /// </summary>
    public static void Map(WebApplication app, string? uiRoot)
    {
        if (uiRoot is null)
        {
            return;
        }

        var files = new PhysicalFileProvider(uiRoot);
        app.Lifetime.ApplicationStopped.Register(files.Dispose);
        app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
        app.UseStaticFiles(new StaticFileOptions { FileProvider = files });
        app.MapFallback(async context =>
        {
            if (context.Request.Path.StartsWithSegments("/api")
                || context.Request.Path.Equals(
                    "/openapi.app.json",
                    StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            if (!HttpMethods.IsGet(context.Request.Method)
                && !HttpMethods.IsHead(context.Request.Method))
            {
                context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
                return;
            }

            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response
                .SendFileAsync(files.GetFileInfo("index.html"))
                .ConfigureAwait(false);
        });
    }

    /// <summary>The startup line's UI part: the served path, or the path that was tried.</summary>
    public static string Describe(string? uiRoot, string uiDirectory) =>
        uiRoot ?? $"none ({Path.GetFullPath(uiDirectory)})";
}
