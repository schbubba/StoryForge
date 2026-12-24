using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using StoryForge.Operations;

namespace StoryForge.App.Web.Operations;

/// <summary>
/// Outbound webhook destination policy. Saves reject literal and obvious
/// internal destinations plus private DNS answers; dispatch re-checks every
/// answer and the default socket connector validates and pins the connected
/// public address. Redirects are never followed.
/// </summary>
internal static class WebhookDestinationPolicy
{
    internal const string BlockedMessage =
        "endpointUrl must resolve to a public address.";

    internal static async Task ValidateForSaveAsync(
        JsonElement? config,
        CancellationToken cancellationToken,
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>>? resolver = null)
    {
        if (!TryReadEndpointUrl(config, out var text))
        {
            return;
        }

        if (!IntegrationValidation.TryParseOutboundEndpointUrl(text, out var uri, out var error))
        {
            throw new OperationsValidationException(error!);
        }

        if (IsLiteralHost(uri!))
        {
            return;
        }

        var addresses = await TryResolveAsync(
                uri!.IdnHost.TrimEnd('.'),
                resolver ?? DefaultResolver,
                cancellationToken)
            .ConfigureAwait(false);
        if (addresses is null)
        {
            // The host may be created before DNS is available. Dispatch fails
            // closed and re-checks every answer before any request is sent.
            return;
        }

        if (!AllPublic(addresses))
        {
            throw new OperationsValidationException(BlockedMessage);
        }
    }

    internal static async Task<bool> IsAllowedForDispatchAsync(
        Uri endpointUrl,
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> resolver,
        CancellationToken cancellationToken)
    {
        if (!IntegrationValidation.TryParseOutboundEndpointUrl(
                endpointUrl.AbsoluteUri,
                out var parsed,
                out _))
        {
            return false;
        }

        if (IsLiteralHost(parsed!))
        {
            return true;
        }

        var addresses = await TryResolveAsync(
                parsed!.IdnHost.TrimEnd('.'),
                resolver,
                cancellationToken)
            .ConfigureAwait(false);
        return addresses is not null && AllPublic(addresses);
    }

    internal static async Task<Stream> ConnectPublicAsync(
        string host,
        int port,
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> resolver,
        CancellationToken cancellationToken,
        Func<IPAddress, int, CancellationToken, Task<Stream>>? connector = null)
    {
        IReadOnlyList<IPAddress> addresses;
        if (IPAddress.TryParse(host.Trim('[', ']'), out var literal))
        {
            addresses = [literal];
        }
        else
        {
            addresses = await TryResolveAsync(
                    host.TrimEnd('.'),
                    resolver,
                    cancellationToken)
                .ConfigureAwait(false)
                ?? throw new WebhookDestinationBlockedException(
                    "The webhook destination could not be resolved.");
        }

        if (!AllPublic(addresses))
        {
            throw new WebhookDestinationBlockedException();
        }

        var connect = connector ?? ConnectSocketAsync;
        Exception? lastFailure = null;
        foreach (var address in addresses)
        {
            try
            {
                return await connect(address, port, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is SocketException or IOException)
            {
                lastFailure = exception;
            }
        }

        throw new WebhookDestinationBlockedException(
            "The webhook destination could not be connected.",
            lastFailure);
    }

    private static async Task<Stream> ConnectSocketAsync(
        IPAddress address,
        int port,
        CancellationToken cancellationToken)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true,
        };
        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, port), cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        return new NetworkStream(socket, ownsSocket: true);
    }

    private static async Task<IReadOnlyList<IPAddress>?> TryResolveAsync(
        string host,
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> resolver,
        CancellationToken cancellationToken)
    {
        try
        {
            return await resolver(host, cancellationToken).ConfigureAwait(false);
        }
        catch (SocketException)
        {
            return null;
        }
    }

    private static bool AllPublic(IReadOnlyList<IPAddress> addresses) =>
        addresses.Count > 0
        && addresses.All(IntegrationValidation.IsPublicAddress);

    internal static async Task<IReadOnlyList<IPAddress>> DefaultResolver(
        string host,
        CancellationToken cancellationToken)
    {
        var addresses = await Dns.GetHostAddressesAsync(host, cancellationToken)
            .ConfigureAwait(false);
        return addresses;
    }

    internal static bool IsLiteralHost(Uri uri) =>
        IPAddress.TryParse(uri.IdnHost.TrimEnd('.').Trim('[', ']'), out _);

    internal static bool TryReadEndpointUrl(JsonElement? config, out string text)
    {
        text = string.Empty;
        if (config is null
            || config.Value.ValueKind != JsonValueKind.Object
            || !config.Value.TryGetProperty("endpointUrl", out var urlElement)
            || urlElement.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        text = urlElement.GetString() ?? string.Empty;
        return true;
    }
}

internal sealed class WebhookDestinationBlockedException : HttpRequestException
{
    public WebhookDestinationBlockedException()
        : base("The webhook destination is not a public address.")
    {
    }

    public WebhookDestinationBlockedException(string message)
        : base(message)
    {
    }

    public WebhookDestinationBlockedException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}
