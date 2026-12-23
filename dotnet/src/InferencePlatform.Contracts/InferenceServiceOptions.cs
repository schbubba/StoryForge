namespace InferencePlatform.Contracts;

/// <summary>
/// Connection settings for <see cref="IInferenceServiceClient"/>.
/// </summary>
/// <remarks>
/// There is deliberately no retry policy and no fallback provider here. Retrying,
/// degrading or substituting an engine is a production decision that must be
/// visible to the caller, so it belongs to the orchestration layer rather than to
/// the transport.
/// </remarks>
public sealed class InferenceServiceOptions
{
    /// <summary>Absolute base address of the Python inference service, without a trailing slash.</summary>
    /// <remarks>
    /// Plaintext <c>http</c> is accepted only for a loopback host, where prompts and
    /// drafts never leave the machine. A remote engine must be reached over <c>https</c>.
    /// </remarks>
    public Uri BaseAddress { get; set; } = new("http://127.0.0.1:8080");

    /// <summary>
    /// API key sent as a Bearer token when the inference service has
    /// authentication enabled. Unset leaves requests anonymous.
    /// </summary>
    /// <remarks>
    /// Keep this value in the environment or another secret source rather than
    /// in committed configuration. It is never logged by the client.
    /// </remarks>
    public string? BearerToken { get; set; }

    /// <summary>
    /// Optional separate API key for runtime administration routes. When unset,
    /// <see cref="BearerToken"/> is used for compatibility with earlier hosts.
    /// </summary>
    public string? AdminBearerToken { get; set; }

    /// <summary>
    /// Upper bound for a non-streaming request, including reading the response
    /// body. Long generations need this raised deliberately; the default matches
    /// the service's own generous provider timeout rather than a fast path.
    /// </summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Maximum time to wait for the next Server-Sent Event once a stream is open.
    /// A stalled engine surfaces as an exception instead of an apparently live
    /// stream that never completes.
    /// </summary>
    public TimeSpan StreamIdleTimeout { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Largest response body the client will read, in bytes. The body is read as a
    /// bounded stream, so a service that overruns this fails instead of growing the
    /// process until it runs out of memory. The default leaves room for a base64
    /// video artifact.
    /// </summary>
    public long MaxResponseBodyBytes { get; set; } = 64L * 1024 * 1024;

    /// <summary>Throws when a setting cannot be used, instead of failing on the first call.</summary>
    public void Validate()
    {
        if (BaseAddress is null || !BaseAddress.IsAbsoluteUri)
        {
            throw new ArgumentException(
                "BaseAddress must be an absolute http(s) URI.", nameof(BaseAddress));
        }

        if (BaseAddress.Scheme != Uri.UriSchemeHttp && BaseAddress.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException(
                $"BaseAddress scheme '{BaseAddress.Scheme}' is not supported; use http or https.",
                nameof(BaseAddress));
        }

        if (BaseAddress.Scheme == Uri.UriSchemeHttp && !BaseAddress.IsLoopback)
        {
            throw new ArgumentException(
                $"BaseAddress '{BaseAddress}' is plaintext http to a non-loopback host; "
                + "use https so prompts and drafts are not sent in clear text.",
                nameof(BaseAddress));
        }

        ValidateToken(BearerToken, nameof(BearerToken));
        ValidateToken(AdminBearerToken, nameof(AdminBearerToken));

        if (RequestTimeout <= TimeSpan.Zero && RequestTimeout != Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(
                nameof(RequestTimeout), RequestTimeout, "RequestTimeout must be positive or infinite.");
        }

        if (StreamIdleTimeout <= TimeSpan.Zero && StreamIdleTimeout != Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(
                nameof(StreamIdleTimeout), StreamIdleTimeout, "StreamIdleTimeout must be positive or infinite.");
        }

        if (MaxResponseBodyBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxResponseBodyBytes),
                MaxResponseBodyBytes,
                "MaxResponseBodyBytes must be positive.");
        }
    }

    private static void ValidateToken(string? token, string name)
    {
        if (!string.IsNullOrWhiteSpace(token)
            && (token.Any(char.IsWhiteSpace) || token.Any(char.IsControl)))
        {
            throw new ArgumentException(
                $"{name} must not contain whitespace or control characters.",
                name);
        }
    }
}
