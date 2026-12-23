using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.App.Web.Settings;
using StoryForge.App.Workflows;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

public sealed class RemoteRuntimeTests
{
    [Fact]
    public async Task Remote_audit_listener_enforces_tls_token_host_and_records_delegation()
    {
        using var data = new TempDirectory();
        var (certificate, fingerprint) = TlsCertificate.Create(data.Path, "127.0.0.1");
        var port = FreePort();
        var remoteUrl = new Uri($"https://localhost:{port}/v1/");
        await using var audit = await AuditServer.StartAsync(
            data.Path,
            new AuditRemoteListener(remoteUrl, IPAddress.Loopback, port, certificate));

        Assert.Equal(remoteUrl, audit.RemoteBaseAddress);
        using (var discovery = JsonDocument.Parse(
                   File.ReadAllText(Path.Combine(data.Path, "audit-service.json"))))
        {
            Assert.Equal(
                remoteUrl.ToString(),
                discovery.RootElement.GetProperty("url").GetString());
        }

        using var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, presented, _, _) =>
                presented is not null
                && string.Equals(
                    TlsCertificate.Fingerprint(new X509Certificate2(presented)),
                    fingerprint,
                    StringComparison.Ordinal),
        };
        using var client = new HttpClient(handler)
        {
            BaseAddress = new Uri($"https://localhost:{port}/"),
        };

        using (var health = await client.GetAsync("/v1/health"))
        {
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        }

        using (var remoteReader = new HttpRequestMessage(HttpMethod.Get, "/v1/events"))
        {
            remoteReader.Headers.Authorization = new AuthenticationHeaderValue(
                "Bearer",
                audit.Tokens.AdminToken);
            using var blockedRead = await client.SendAsync(remoteReader);
            Assert.Equal(HttpStatusCode.NotFound, blockedRead.StatusCode);
        }

        using (var remotePurge = new HttpRequestMessage(HttpMethod.Post, "/v1/retention/purge"))
        {
            remotePurge.Headers.Authorization = new AuthenticationHeaderValue(
                "Bearer",
                audit.Tokens.AdminToken);
            remotePurge.Content = new StringContent(
                """{"before":"2026-01-01T00:00:00Z"}""",
                Encoding.UTF8,
                "application/json");
            using var blockedPurge = await client.SendAsync(remotePurge);
            Assert.Equal(HttpStatusCode.NotFound, blockedPurge.StatusCode);
        }

        var submission = new AuditEventSubmission(
            AuditContract.SchemaVersion,
            null,
            "config.updated",
            "administration",
            DateTimeOffset.UtcNow,
            "success",
            "info",
            new AuditActorRef("service", "runtime", "workflow-runtime"),
            [new AuditActorRef("human", "u_owner", "Owner")],
            new AuditTargetRef("runtime_config", "runtime"),
            "update",
            null,
            null,
            new AuditSourceRef("workflow-runtime"));
        var json = JsonSerializer.Serialize(submission, AuditContract.Json);

        using (var unauthorized = await PostEventAsync(client, json, token: null))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        }

        using (var posted = await PostEventAsync(
                   client,
                   json,
                   audit.Tokens.RuntimeProducerToken))
        {
            Assert.Equal(HttpStatusCode.Created, posted.StatusCode);
        }

        var stored = audit.Service
            .Query(new AuditQuery(EventType: "config.updated"))
            .Items
            .Single();
        Assert.Equal("workflow-runtime", stored.Actor.Name);
        var delegated = Assert.Single(stored.Delegation);
        Assert.Equal("human", delegated.Type);
        Assert.Equal("u_owner", delegated.Id);
        Assert.Equal("Owner", delegated.Name);

        using var wrongHost = new HttpRequestMessage(HttpMethod.Get, "/v1/health");
        wrongHost.Headers.Host = "attacker.example";
        using var wrongHostResponse = await client.SendAsync(wrongHost);
        Assert.Equal(HttpStatusCode.BadRequest, wrongHostResponse.StatusCode);
    }

    [Fact]
    public async Task Network_host_wires_the_remote_audit_listener_and_discovery_url()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        var auditPort = FreePort();
        var remoteUrl = new Uri($"https://localhost:{auditPort}/v1/");
        await using var server = await new WebCommand().StartAsync(
            NetworkOptions(data.Path) with
            {
                CreateCertificate = true,
                AuditRemoteUrl = remoteUrl.ToString(),
                McpAutoStartBridge = false,
            });

        Assert.Equal(remoteUrl, server.AuditRemoteBaseAddress);
        using var discovery = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(data.Path, "audit-service.json")));
        Assert.Equal(
            remoteUrl.ToString(),
            discovery.RootElement.GetProperty("url").GetString());

        using var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, presented, _, _) =>
                presented is not null
                && string.Equals(
                    TlsCertificate.Fingerprint(new X509Certificate2(presented)),
                    server.Fingerprint,
                    StringComparison.Ordinal),
        };
        using var auditClient = new HttpClient(handler)
        {
            BaseAddress = new Uri($"https://localhost:{auditPort}/"),
        };
        using var health = await auditClient.GetAsync("/v1/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);

        using var tokenDocument = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(data.Path, "audit-runtime-token.json")));
        var runtimeToken = tokenDocument.RootElement.GetProperty("token").GetString()!;
        Assert.False(string.IsNullOrWhiteSpace(runtimeToken));
    }

    [Fact]
    public void Audit_remote_listener_configuration_rejects_unsafe_values()
    {
        using var data = new TempDirectory();
        var (certificate, _) = TlsCertificate.Create(data.Path, "127.0.0.1");

        Assert.Throws<InvalidOperationException>(() =>
            WebCommand.ResolveAuditRemoteListener(
                "https://localhost:5181/v1/",
                SecurityMode.LocalOwner,
                IPAddress.Loopback,
                5180,
                certificate: null));
        Assert.Throws<ArgumentException>(() =>
            WebCommand.ResolveAuditRemoteListener(
                "http://localhost:5181/v1/",
                SecurityMode.Network,
                IPAddress.Loopback,
                5180,
                certificate));
        Assert.Throws<ArgumentException>(() =>
            WebCommand.ResolveAuditRemoteListener(
                "https://localhost:5180/v1/",
                SecurityMode.Network,
                IPAddress.Loopback,
                5180,
                certificate));
        Assert.Throws<ArgumentException>(() =>
            WebCommand.ResolveAuditRemoteListener(
                "https://localhost:5181/other/",
                SecurityMode.Network,
                IPAddress.Loopback,
                5180,
                certificate));
    }

    [Fact]
    public async Task Runtime_admin_transport_uses_admin_key_and_step_client_uses_inference_key()
    {
        string? adminAuthorization = null;
        using var adminHttp = new HttpClient(new RecordingHandler(request =>
        {
            adminAuthorization = request.Headers.Authorization?.ToString();
            return JsonResponse("""
                {
                  "config": { "providers": {}, "integration_endpoints": {} },
                  "integrations": [],
                  "media_integrations": []
                }
                """);
        }))
        {
            BaseAddress = new Uri("http://runtime.test"),
        };
        using var transport = new ProviderSettingsTransport(
            new Uri("http://runtime.test"),
            "admin-key",
            httpClient: adminHttp);
        await transport.ReadConfigAsync();
        Assert.Equal("Bearer admin-key", adminAuthorization);

        string? stepAuthorization = null;
        using var stepHttp = new HttpClient(new RecordingHandler(request =>
        {
            stepAuthorization = request.Headers.Authorization?.ToString();
            return JsonResponse("""
                {
                  "status": "succeeded",
                  "outputs": {},
                  "diagnostics": []
                }
                """);
        }));
        using var stepClient = new WorkflowStepRuntimeClient(
            new Uri("http://runtime.test"),
            "inference-key",
            httpClient: stepHttp);
        var request = new WorkflowStepRequest(
            "run_1",
            "workflow",
            "1.0.0",
            "draft",
            "text.generate",
            "1.0.0",
            new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, JsonNode?>(StringComparer.Ordinal),
            "text");
        var response = await stepClient.ExecuteAsync(request);
        Assert.Equal("succeeded", response.Status);
        Assert.Equal("Bearer inference-key", stepAuthorization);
    }

    [Fact]
    public async Task Runtime_clients_refuse_automatic_redirects()
    {
        await using var redirect = await RedirectServer.StartAsync();

        using var stepClient = new WorkflowStepRuntimeClient(redirect.BaseAddress);
        var request = new WorkflowStepRequest(
            "run_redirect",
            "workflow",
            "1.0.0",
            "draft",
            "text.generate",
            "1.0.0",
            new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, JsonNode?>(StringComparer.Ordinal),
            "text");
        var response = await stepClient.ExecuteAsync(request);
        Assert.Equal("failed", response.Status);
        Assert.Contains(
            response.Diagnostics,
            item => item.Contains("HTTP 302", StringComparison.Ordinal));
        Assert.Equal(1, redirect.RequestCount);

        using var transport = new ProviderSettingsTransport(
            redirect.BaseAddress,
            "admin-key",
            TimeSpan.FromSeconds(2));
        var error = await Assert.ThrowsAsync<ProviderSettingsException>(
            () => transport.ReadConfigAsync());
        Assert.Equal(302, error.StatusCode);
        Assert.Equal(2, redirect.RequestCount);
    }

    [Fact]
    public void Network_mode_warns_when_binding_all_interfaces()
    {
        var warning = WebCommand.AllInterfacesBindWarning(
            SecurityMode.Network,
            bindsAllInterfaces: true);
        Assert.NotNull(warning);
        Assert.Contains("binds all interfaces", warning, StringComparison.Ordinal);
        Assert.Null(WebCommand.AllInterfacesBindWarning(
            SecurityMode.Network,
            bindsAllInterfaces: false));
        Assert.Null(WebCommand.AllInterfacesBindWarning(
            SecurityMode.LocalOwner,
            bindsAllInterfaces: true));
        Assert.True(WebCommand.IsAllInterfacesHost("0.0.0.0"));
        Assert.True(WebCommand.IsAllInterfacesHost("::"));
        Assert.False(WebCommand.IsAllInterfacesHost("127.0.0.1"));
    }

    private static async Task<HttpResponseMessage> PostEventAsync(
        HttpClient client,
        string json,
        string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/events")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await client.SendAsync(request);
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task SetupOwnerAsync(string data)
    {
        await using var local = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data, "no-ui"),
            McpAutoStartBridge = false,
        });
        using var client = local.CreateClient();
        var response = await client.PostAsJsonAsync(
            "/api/auth/setup",
            new
            {
                token = local.SetupToken,
                name = "owner",
                password = "correct horse battery",
            });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static WebCommandOptions NetworkOptions(string data) => new()
    {
        Host = "127.0.0.1",
        Port = 0,
        Mode = SecurityMode.Network,
        DataDirectory = data,
        WorkflowsDirectory = RepositoryPath("workflows"),
        UiDirectory = Path.Combine(data, "no-ui"),
    };

    private static string RepositoryPath(string relative)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        var root = directory?.FullName
            ?? throw new InvalidOperationException("The repository root was not found.");
        return Path.Combine(root, relative);
    }

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"storyforge-remote-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}

internal sealed class RedirectServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Task _server;
    private int _requestCount;

    private RedirectServer(TcpListener listener, int port)
    {
        _listener = listener;
        BaseAddress = new Uri($"http://127.0.0.1:{port}/");
        _server = ServeAsync();
    }

    public Uri BaseAddress { get; }

    public int RequestCount => Volatile.Read(ref _requestCount);

    public static Task<RedirectServer> StartAsync()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        return Task.FromResult(new RedirectServer(listener, port));
    }

    private async Task ServeAsync()
    {
        while (!_cancellation.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_cancellation.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (SocketException)
            {
                return;
            }

            using (client)
            {
                Interlocked.Increment(ref _requestCount);
                using var stream = client.GetStream();
                var buffer = new byte[8192];
                try
                {
                    await stream.ReadAsync(buffer, _cancellation.Token);
                    var response = Encoding.ASCII.GetBytes(
                        "HTTP/1.1 302 Found\r\n"
                        + "Location: http://127.0.0.1:1/redirected\r\n"
                        + "Content-Length: 0\r\n"
                        + "Connection: close\r\n\r\n");
                    await stream.WriteAsync(response, _cancellation.Token);
                    await stream.FlushAsync(_cancellation.Token);
                }
                catch (IOException)
                {
                }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cancellation.Cancel();
        _listener.Stop();
        try
        {
            await _server;
        }
        catch (OperationCanceledException)
        {
        }

        _cancellation.Dispose();
    }
}
