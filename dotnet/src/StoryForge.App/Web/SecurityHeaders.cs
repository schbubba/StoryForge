using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace StoryForge.App.Web;

/// <summary>
/// Browser security headers. HSTS applies only when the listener uses TLS.
/// HTML also gets the frame, content-type and CSP rules; JSON gets HSTS only.
/// </summary>
internal static class SecurityHeaders
{
    internal const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; "
        + "img-src 'self' data:; font-src 'self'; connect-src 'self'; "
        + "object-src 'none'; base-uri 'none'; frame-ancestors 'none'; "
        + "form-action 'self'";

    public static void Use(WebApplication app, bool secureTransport)
    {
        app.Use(async (context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                var headers = context.Response.Headers;
                if (secureTransport)
                {
                    headers.StrictTransportSecurity = "max-age=31536000";
                }

                var contentType = context.Response.ContentType;
                if (contentType is not null
                    && contentType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase))
                {
                    headers.XContentTypeOptions = "nosniff";
                    headers.XFrameOptions = "DENY";
                    headers.ContentSecurityPolicy = ContentSecurityPolicy;
                }

                return Task.CompletedTask;
            });

            await next(context).ConfigureAwait(false);
        });
    }
}
