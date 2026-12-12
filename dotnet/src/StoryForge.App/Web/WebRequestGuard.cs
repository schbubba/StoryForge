using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Http;

namespace StoryForge.App.Web;

/// <summary>
/// Request checks for the host server. Binding alone does not stop DNS
/// rebinding, so a request must name this server as its Host and a change must
/// come from the caller's own origin.
/// </summary>
internal static class WebRequestGuard
{
    /// <summary>
    /// True when the Host header names this server on the port this connection
    /// was accepted on. Network mode also accepts the configured LAN hosts.
    /// </summary>
    public static bool IsAllowedHost(
        string? host,
        int localPort,
        IReadOnlyCollection<string>? allowedHosts = null)
    {
        if (string.IsNullOrWhiteSpace(host)
            || !Uri.TryCreate($"{Uri.UriSchemeHttp}://{host}", UriKind.Absolute, out var uri))
        {
            return false;
        }

        return IsAllowedAuthority(uri, localPort, allowedHosts);
    }

    /// <summary>
    /// True when an Origin is same-origin, or absent as it is for non-browser
    /// clients such as curl. A rebinding page cannot omit Origin from a fetch,
    /// and its Host is refused anyway, so absence is safe to allow.
    /// </summary>
    public static bool IsSameOrigin(
        string? origin,
        int localPort,
        string scheme,
        IReadOnlyCollection<string>? allowedHosts = null)
    {
        if (string.IsNullOrWhiteSpace(origin))
        {
            return true;
        }

        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri))
        {
            return false;
        }

        return string.Equals(uri.Scheme, scheme, StringComparison.Ordinal)
            && IsAllowedAuthority(uri, localPort, allowedHosts);
    }

    /// <summary>The hosts a Network mode host answers to.</summary>
    public static IReadOnlyCollection<string> AllowedHosts(string bindAddress)
    {
        var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "localhost",
            Dns.GetHostName(),
        };
        if (IPAddress.TryParse(bindAddress.Trim('[', ']'), out var bind)
            && !bind.Equals(IPAddress.Any)
            && !bind.Equals(IPAddress.IPv6Any)
            && !IPAddress.IsLoopback(bind))
        {
            hosts.Add(bind.ToString());
        }

        try
        {
            foreach (var address in Dns.GetHostAddresses(Dns.GetHostName()))
            {
                if (!IPAddress.IsLoopback(address))
                {
                    hosts.Add(address.ToString());
                }
            }
        }
        catch (SocketException)
        {
            // A machine without a resolvable name still accepts its bind IP.
        }

        return hosts;
    }

    private static bool IsAllowedAuthority(
        Uri uri,
        int localPort,
        IReadOnlyCollection<string>? allowedHosts)
    {
        if (uri.Port != localPort)
        {
            return false;
        }

        var host = uri.Host.TrimEnd('.');
        if (IsLoopbackHost(host))
        {
            return true;
        }

        return allowedHosts?.Contains(host, StringComparer.OrdinalIgnoreCase) == true;
    }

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

        return IPAddress.TryParse(value, out var address) && IPAddress.IsLoopback(address);
    }

    /// <summary>True for the methods that change state.</summary>
    public static bool IsUnsafeMethod(string method) =>
        HttpMethods.IsPost(method)
        || HttpMethods.IsPut(method)
        || HttpMethods.IsDelete(method)
        || HttpMethods.IsPatch(method);
}
