using Microsoft.AspNetCore.Http;

namespace StoryForge.App.Web;

/// <summary>
/// Request checks for the local review server. Loopback binding alone does not
/// stop DNS rebinding, so a request must name this server as its Host and a
/// change must come from the page's own origin.
/// </summary>
internal static class WebRequestGuard
{
    /// <summary>
    /// True when the Host header names a loopback address on the port this
    /// connection was accepted on, so a rebinding page's name is refused.
    /// </summary>
    public static bool IsAllowedHost(string? host, int localPort)
    {
        if (string.IsNullOrWhiteSpace(host)
            || !Uri.TryCreate($"http://{host}", UriKind.Absolute, out var uri))
        {
            return false;
        }

        return IsLoopbackAuthority(uri, localPort);
    }

    /// <summary>
    /// True when an Origin is same-origin, or absent as it is for non-browser
    /// clients such as curl. A rebinding page cannot omit Origin from a fetch,
    /// and its Host is refused anyway, so absence is safe to allow. The scheme
    /// is http because the server only binds plain http.
    /// </summary>
    public static bool IsSameOrigin(string? origin, int localPort)
    {
        if (string.IsNullOrWhiteSpace(origin))
        {
            return true;
        }

        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri))
        {
            return false;
        }

        return string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.Ordinal)
            && IsLoopbackAuthority(uri, localPort);
    }

    /// <summary>
    /// True for a loopback host on this server's port. A trailing dot is the
    /// same host, so ``localhost.`` is accepted.
    /// </summary>
    private static bool IsLoopbackAuthority(Uri uri, int localPort) =>
        IsLoopbackHost(uri.Host) && uri.Port == localPort;

    /// <summary>True for localhost or any loopback address, with brackets or a trailing dot.</summary>
    public static bool IsLoopbackHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        var value = host.Trim().TrimEnd('.').Trim('[', ']');
        if (string.Equals(value, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return System.Net.IPAddress.TryParse(value, out var address)
            && System.Net.IPAddress.IsLoopback(address);
    }

    /// <summary>True for the methods that change review state.</summary>
    public static bool IsUnsafeMethod(string method) =>
        HttpMethods.IsPost(method)
        || HttpMethods.IsPut(method)
        || HttpMethods.IsDelete(method)
        || HttpMethods.IsPatch(method);
}
