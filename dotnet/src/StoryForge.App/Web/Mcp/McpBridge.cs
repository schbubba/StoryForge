using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;

namespace StoryForge.App.Web.Mcp;

internal sealed record McpBridgeRequest(
    byte[] Body,
    string ContentType,
    IReadOnlyDictionary<string, string> Headers,
    string DelegationToken);

internal sealed class McpBridgeResponse : IAsyncDisposable
{
    private readonly HttpResponseMessage _response;

    public McpBridgeResponse(
        HttpResponseMessage response,
        int statusCode,
        string? contentType,
        IReadOnlyDictionary<string, string> headers)
    {
        _response = response;
        StatusCode = statusCode;
        ContentType = contentType;
        Headers = headers;
        Body = response.Content.ReadAsStream();
    }

    public int StatusCode { get; }

    public string? ContentType { get; }

    public IReadOnlyDictionary<string, string> Headers { get; }

    public Stream Body { get; }

    public async ValueTask DisposeAsync()
    {
        await Body.DisposeAsync().ConfigureAwait(false);
        _response.Dispose();
    }
}

internal sealed class McpBridgeUnavailableException : Exception
{
    public McpBridgeUnavailableException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

internal interface IMcpBridge : IDisposable
{
    Task<McpBridgeResponse> ForwardAsync(
        McpBridgeRequest request,
        CancellationToken cancellationToken);
}

internal static class McpBridgeHeaders
{
    public const string Secret = "X-StoryForge-Bridge-Secret";
    public const string Delegation = "X-StoryForge-Delegation";
}

internal sealed class HttpMcpBridge : IMcpBridge
{
    private readonly HttpClient _client;
    private readonly Uri _endpoint;
    private readonly string _secret;

    public HttpMcpBridge(
        Uri baseAddress,
        string secret,
        HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(baseAddress);
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        if (!WebRequestGuard.IsLoopbackHost(baseAddress.Host))
        {
            throw new ArgumentException(
                "The MCP bridge must use a loopback address.",
                nameof(baseAddress));
        }

        _secret = secret;
        var baseUri = baseAddress.AbsoluteUri.EndsWith("/", StringComparison.Ordinal)
            ? baseAddress
            : new Uri(baseAddress.AbsoluteUri + "/");
        _endpoint = new Uri(baseUri, "mcp");
        _client = handler is null
            ? new HttpClient(new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                AutomaticDecompression = DecompressionMethods.None,
            })
            {
                Timeout = Timeout.InfiniteTimeSpan,
            }
            : new HttpClient(handler)
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };
    }

    public async Task<McpBridgeResponse> ForwardAsync(
        McpBridgeRequest request,
        CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, _endpoint);
        var content = new ByteArrayContent(request.Body);
        content.Headers.TryAddWithoutValidation("Content-Type", request.ContentType);
        message.Content = content;
        foreach (var header in request.Headers)
        {
            if (string.Equals(header.Key, "Content-Type", StringComparison.OrdinalIgnoreCase)
                || string.Equals(header.Key, "Authorization", StringComparison.OrdinalIgnoreCase)
                || string.Equals(header.Key, "Cookie", StringComparison.OrdinalIgnoreCase)
                || string.Equals(header.Key, "Origin", StringComparison.OrdinalIgnoreCase)
                || string.Equals(header.Key, "Host", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            message.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        message.Headers.TryAddWithoutValidation(McpBridgeHeaders.Secret, _secret);
        message.Headers.TryAddWithoutValidation(
            McpBridgeHeaders.Delegation,
            request.DelegationToken);
        HttpResponseMessage response;
        try
        {
            response = await _client
                .SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (HttpRequestException exception)
        {
            throw new McpBridgeUnavailableException(
                "The MCP adapter bridge could not be reached.",
                exception);
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in response.Headers)
        {
            if (header.Key.StartsWith("Mcp-", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(header.Key, "Mcp-Session-Id", StringComparison.OrdinalIgnoreCase))
            {
                headers[header.Key] = string.Join(", ", header.Value);
            }
        }

        return new McpBridgeResponse(
            response,
            (int)response.StatusCode,
            response.Content.Headers.ContentType?.ToString(),
            headers);
    }

    public void Dispose() => _client.Dispose();
}

/// <summary>Holds the optional loopback bridge for one host process.</summary>
internal sealed class McpBridgeRuntime : IDisposable
{
    private IMcpBridge? _bridge;

    public IMcpBridge? Bridge => _bridge;

    public void SetBridge(IMcpBridge bridge)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        _bridge?.Dispose();
        _bridge = bridge;
    }

    public void Dispose()
    {
        _bridge?.Dispose();
        _bridge = null;
    }
}

/// <summary>
/// Starts the optional Python MCP adapter on a loopback ephemeral port. The
/// bridge secret is passed only in the child environment, never on the command
/// line or in logs.
/// </summary>
internal sealed class PythonMcpBridgeProcess : IMcpBridge
{
    private const string BridgeSecretEnvironment = "STORYFORGE_MCP_BRIDGE_SECRET";
    private readonly Process _process;
    private readonly HttpMcpBridge _bridge;
    private readonly CancellationTokenSource _drain;

    private PythonMcpBridgeProcess(
        Process process,
        HttpMcpBridge bridge,
        CancellationTokenSource drain)
    {
        _process = process;
        _bridge = bridge;
        _drain = drain;
    }

    public static string? ResolvePythonPath(WebCommandOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.McpPythonPath)
            && File.Exists(options.McpPythonPath))
        {
            return options.McpPythonPath;
        }

        var configured = Environment.GetEnvironmentVariable("STORYFORGE__PYTHON");
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
        {
            return configured;
        }

        var baseDirectory = AppContext.BaseDirectory;
        foreach (var relative in new[]
                 {
                     Path.Combine("..", "python", "bin", "python3"),
                     Path.Combine("..", "python", "python.exe"),
                     Path.Combine("python", "bin", "python3"),
                     Path.Combine("python", "python.exe"),
                 })
        {
            var candidate = Path.GetFullPath(Path.Combine(baseDirectory, relative));
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        foreach (var root in CandidateRoots(baseDirectory))
        {
            foreach (var relative in new[]
                     {
                         Path.Combine(".venv", "Scripts", "python.exe"),
                         Path.Combine(".venv", "bin", "python"),
                         Path.Combine(".venv", "bin", "python3"),
                     })
            {
                var candidate = Path.Combine(root, relative);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static IEnumerable<string> CandidateRoots(string start)
    {
        var directory = new DirectoryInfo(start);
        for (var depth = 0; depth < 8 && directory is not null; depth++)
        {
            yield return directory.FullName;
            directory = directory.Parent;
        }
    }

    private static string? FindSourceRoot(string? pythonPath)
    {
        var starts = new List<string> { AppContext.BaseDirectory };
        if (!string.IsNullOrWhiteSpace(pythonPath)
            && Path.GetDirectoryName(pythonPath) is { Length: > 0 } directory)
        {
            starts.Add(directory);
        }

        foreach (var start in starts)
        {
            foreach (var root in CandidateRoots(start))
            {
                if (File.Exists(Path.Combine(root, "AGENTS.md"))
                    || Directory.Exists(Path.Combine(root, "src", "inference", "mcp")))
                {
                    return root;
                }
            }
        }

        return null;
    }

    private static readonly string[] InheritedEnvironmentKeys =
    [
        "PATH",
        "PATHEXT",
        "SYSTEMROOT",
        "WINDIR",
        "COMSPEC",
        "TEMP",
        "TMP",
        "TMPDIR",
        "HOME",
        "USERPROFILE",
        "APPDATA",
        "LOCALAPPDATA",
        "PROGRAMDATA",
        "PROGRAMFILES",
        "PROGRAMFILES(X86)",
        "NUMBER_OF_PROCESSORS",
        "PROCESSOR_ARCHITECTURE",
        "OS",
        "LANG",
        "LC_ALL",
        "PYTHONPATH",
        "PYTHONIOENCODING",
        "PYTHONUTF8",
        "VIRTUAL_ENV",
        "LD_LIBRARY_PATH",
        "DYLD_LIBRARY_PATH",
    ];

    /// <summary>
    /// Builds the child start info with a minimal environment. Secrets from the
    /// host environment (runtime bearer, certificate password, bootstrap tokens)
    /// are deliberately not copied to the adapter process.
    /// </summary>
    internal static ProcessStartInfo BuildStartInfo(
        string python,
        string hostUrl,
        string dataDirectory,
        int port,
        string secret,
        IReadOnlyDictionary<string, string?>? parentEnvironment = null)
    {
        string? Read(string name)
        {
            if (parentEnvironment is null)
            {
                return Environment.GetEnvironmentVariable(name);
            }

            foreach (var item in parentEnvironment)
            {
                if (string.Equals(item.Key, name, StringComparison.OrdinalIgnoreCase))
                {
                    return item.Value;
                }
            }

            return null;
        }

        var sourceRoot = FindSourceRoot(python);
        var start = new ProcessStartInfo
        {
            FileName = python,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = sourceRoot
                ?? Path.GetDirectoryName(python)
                ?? AppContext.BaseDirectory,
        };
        start.Environment.Clear();
        foreach (var key in InheritedEnvironmentKeys)
        {
            if (Read(key) is { Length: > 0 } value)
            {
                start.Environment[key] = value;
            }
        }

        if (sourceRoot is not null
            && Directory.Exists(Path.Combine(sourceRoot, "src", "inference", "mcp")))
        {
            var sourcePath = Path.Combine(sourceRoot, "src");
            start.Environment.TryGetValue("PYTHONPATH", out var existingPath);
            start.Environment["PYTHONPATH"] = string.IsNullOrWhiteSpace(existingPath)
                ? sourcePath
                : sourcePath + Path.PathSeparator + existingPath;
        }

        start.ArgumentList.Add("-m");
        start.ArgumentList.Add("inference.mcp");
        start.ArgumentList.Add("--bridge");
        start.ArgumentList.Add("--host");
        start.ArgumentList.Add("127.0.0.1");
        start.ArgumentList.Add("--port");
        start.ArgumentList.Add(port.ToString(CultureInfo.InvariantCulture));
        start.Environment[BridgeSecretEnvironment] = secret;
        start.Environment["STORYFORGE_MCP_HOST_URL"] = hostUrl;
        start.Environment["PYTHONUNBUFFERED"] = "1";
        start.Environment["PYTHONIOENCODING"] = "utf-8";
        var caBundle = Read("STORYFORGE_MCP_CA_BUNDLE");
        if (string.IsNullOrWhiteSpace(caBundle))
        {
            var localCa = Path.Combine(dataDirectory, "certs", "ca.crt");
            if (File.Exists(localCa))
            {
                caBundle = localCa;
            }
        }

        if (!string.IsNullOrWhiteSpace(caBundle))
        {
            start.Environment["STORYFORGE_MCP_CA_BUNDLE"] = caBundle;
        }

        return start;
    }

    public static async Task<PythonMcpBridgeProcess?> StartAsync(
        WebCommandOptions options,
        string hostUrl,
        string dataDirectory,
        ILogger? logger,
        CancellationToken cancellationToken)
    {
        var python = ResolvePythonPath(options);
        if (python is null)
        {
            logger?.LogWarning(
                "MCP bridge is unavailable: no Python runtime was found.");
            return null;
        }

        var secret = NewSecret();
        var port = FreePort();
        var start = BuildStartInfo(python, hostUrl, dataDirectory, port, secret);

        Process process;
        try
        {
            process = Process.Start(start)
                ?? throw new InvalidOperationException("The MCP bridge process did not start.");
        }
        catch (Exception exception) when (
            exception is InvalidOperationException
                or System.ComponentModel.Win32Exception)
        {
            logger?.LogWarning(
                "MCP bridge could not start: {Type}",
                exception.GetType().Name);
            return null;
        }

        var drain = new CancellationTokenSource();
        _ = Task.Run(() => DrainAsync(process.StandardOutput, logger, secret, drain.Token));
        _ = Task.Run(() => DrainAsync(process.StandardError, logger, secret, drain.Token));
        using var healthClient = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
        })
        {
            Timeout = TimeSpan.FromSeconds(1),
        };
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        try
        {
            while (DateTimeOffset.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (process.HasExited)
                {
                    break;
                }

                try
                {
                    using var request = new HttpRequestMessage(
                        HttpMethod.Get,
                        $"http://127.0.0.1:{port}/bridge/health");
                    request.Headers.TryAddWithoutValidation(
                        McpBridgeHeaders.Secret,
                        secret);
                    using var response = await healthClient
                        .SendAsync(request, cancellationToken)
                        .ConfigureAwait(false);
                    if (response.IsSuccessStatusCode)
                    {
                        var bridge = new HttpMcpBridge(
                            new Uri($"http://127.0.0.1:{port}"),
                            secret);
                        return new PythonMcpBridgeProcess(process, bridge, drain);
                    }
                }
                catch (Exception exception) when (
                    exception is HttpRequestException
                        or TaskCanceledException
                        or IOException)
                {
                    // The adapter is still starting.
                }

                await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch
        {
            drain.Cancel();
            Kill(process);
            process.Dispose();
            drain.Dispose();
            throw;
        }

        drain.Cancel();
        Kill(process);
        process.Dispose();
        drain.Dispose();
        logger?.LogWarning("MCP bridge did not become ready.");
        return null;
    }

    public Task<McpBridgeResponse> ForwardAsync(
        McpBridgeRequest request,
        CancellationToken cancellationToken) =>
        _bridge.ForwardAsync(request, cancellationToken);

    public void Dispose()
    {
        _drain.Cancel();
        Kill(_process);
        _process.Dispose();
        _bridge.Dispose();
        _drain.Dispose();
    }

    private static async Task DrainAsync(
        StreamReader reader,
        ILogger? logger,
        string secret,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            string? line;
            try
            {
                line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException)
            {
                return;
            }

            if (line is null)
            {
                return;
            }

            logger?.LogDebug(
                "mcp-bridge: {Line}",
                line.Replace(secret, "<redacted>", StringComparison.Ordinal));
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(2000);
            }
        }
        catch (Exception exception) when (
            exception is InvalidOperationException
                or System.ComponentModel.Win32Exception
                or NotSupportedException)
        {
        }
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    private static string NewSecret() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
}
