using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.App.Workflows;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>
/// Repeatable acceptance for a remote runtime boundary: HTTPS runtime and audit
/// listener, separate inference/admin keys, contract and readiness checks, one
/// step with host-issued capability, delegated operator audit metadata and the
/// remote audit transport.
/// </summary>
public sealed class RemoteRuntimeAcceptanceTests
{
    private const string InferenceKey = "runtime-inference-key";
    private const string AdminKey = "runtime-admin-key";

    [Fact]
    public async Task Remote_runtime_boundary_covers_tls_keys_contract_step_capability_audit_and_delegation()
    {
        using var hostData = new TempDirectory();
        using var runtimeData = new TempDirectory();
        await SetupOwnerAsync(hostData.Path);
        var (runtimeCertificate, runtimeFingerprint) =
            TlsCertificate.Create(runtimeData.Path, "127.0.0.1");
        var runtimePort = FreePort();
        var auditPort = FreePort();
        var runtimeUrl = $"https://localhost:{runtimePort}";
        var auditRemote = new Uri($"https://localhost:{auditPort}/v1/");

        string? delegatedHeader = null;
        string? stepRequestBody = null;
        string? stepAuthorization = null;
        string? adminAuthorization = null;
        string? runtimeAuditToken = null;
        string? hostAuditFingerprint = null;

        using var runtimeHandler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, presented, _, _) =>
                presented is not null
                && string.Equals(
                    TlsCertificate.Fingerprint(new X509Certificate2(presented)),
                    runtimeFingerprint,
                    StringComparison.Ordinal),
        };
        using var hostRuntimeHttp = new HttpClient(runtimeHandler)
        {
            BaseAddress = new Uri(runtimeUrl),
        };
        await using var host = await new WebCommand().StartAsync(
            NetworkOptions(hostData.Path) with
            {
                CreateCertificate = true,
                InferenceBaseAddress = new Uri(runtimeUrl),
                BearerToken = InferenceKey,
                AdminBearerToken = AdminKey,
                RuntimeHttpClient = hostRuntimeHttp,
                AuditRemoteUrl = auditRemote.ToString(),
                McpAutoStartBridge = false,
            });
        Assert.Equal(auditRemote, host.AuditRemoteBaseAddress);
        hostAuditFingerprint = host.Fingerprint;
        Assert.False(string.IsNullOrWhiteSpace(hostAuditFingerprint));
        using (var tokenDocument = JsonDocument.Parse(
                   File.ReadAllText(Path.Combine(hostData.Path, "audit-runtime-token.json"))))
        {
            runtimeAuditToken = tokenDocument.RootElement.GetProperty("token").GetString();
        }

        Assert.False(string.IsNullOrWhiteSpace(runtimeAuditToken));
        using var auditHandler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, presented, _, _) =>
                presented is not null
                && string.Equals(
                    TlsCertificate.Fingerprint(new X509Certificate2(presented)),
                    hostAuditFingerprint,
                    StringComparison.Ordinal),
        };
        using var auditClient = new HttpClient(auditHandler)
        {
            BaseAddress = new Uri($"https://localhost:{auditPort}/"),
        };

        var runtimeBuilder = WebApplication.CreateSlimBuilder();
        runtimeBuilder.Logging.ClearProviders();
        runtimeBuilder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Listen(
                IPAddress.Loopback,
                runtimePort,
                listen => listen.UseHttps(runtimeCertificate));
        });
        await using var runtimeApp = runtimeBuilder.Build();

        runtimeApp.MapGet("/v1/health", () => Results.Ok(new
        {
            status = "healthy",
            version = "1.0.0",
            contract_version = "1.0.0",
            catalog_hash = "acceptance",
            details = new
            {
                workflow_step_contract_version =
                    WorkflowRuntimeContract.ExpectedStepContractVersion,
            },
        }));

        runtimeApp.MapGet("/v1/capabilities", (HttpContext context) =>
        {
            adminAuthorization = context.Request.Headers.Authorization.ToString();
            if (!IsBearer(context, AdminKey))
            {
                return Results.Json(new { error = "admin key required" }, statusCode: 403);
            }

            return Results.Ok(new
            {
                capabilities = Array.Empty<object>(),
                providers = new[]
                {
                    new { provider_id = "local-fake", model_count = 1 },
                },
                models = Array.Empty<object>(),
                media_engines = Array.Empty<object>(),
            });
        });

        runtimeApp.MapGet("/v1/admin/config", (HttpContext context) =>
        {
            adminAuthorization = context.Request.Headers.Authorization.ToString();
            if (!IsBearer(context, AdminKey))
            {
                return Results.Json(new { error = "admin key required" }, statusCode: 403);
            }

            return Results.Ok(new
            {
                config = new
                {
                    providers = new Dictionary<string, bool> { ["local-fake"] = true },
                    integration_endpoints = new Dictionary<string, string>
                    {
                        ["local-fake"] = "http://127.0.0.1:8081",
                    },
                },
                integrations = new[]
                {
                    new
                    {
                        definition_id = "local-fake",
                        enabled = true,
                        verified = true,
                        api_key_set = true,
                        api_key_source = "managed",
                        restart_required = false,
                        warning = (string?)null,
                        base_url = "http://127.0.0.1:8081",
                    },
                },
                media_integrations = Array.Empty<object>(),
            });
        });

        runtimeApp.MapPost(
            "/v1/admin/integrations/local-fake/verify",
            async (HttpContext context) =>
            {
                adminAuthorization = context.Request.Headers.Authorization.ToString();
                if (!IsBearer(context, AdminKey))
                {
                    return Results.Json(new { error = "admin key required" }, statusCode: 403);
                }

                delegatedHeader = context.Request
                    .Headers["X-StoryForge-Delegated-Actor"]
                    .ToString();
                await RecordRuntimeAuditAsync(
                    auditClient,
                    runtimeAuditToken!,
                    "integration.verified",
                    "administration",
                    "verify",
                    "integration",
                    "local-fake",
                    delegatedHeader).ConfigureAwait(false);
                return Results.Ok(new
                {
                    definition_id = "local-fake",
                    base_url = "http://127.0.0.1:8081",
                    health_method = "GET",
                    health_path = "/v1/models",
                    status_code = 200,
                    latency_ms = 1.0,
                    verified_at = DateTimeOffset.UtcNow,
                });
            });

        runtimeApp.MapPost("/v1/workflow/steps/execute", async (HttpContext context) =>
        {
            stepAuthorization = context.Request.Headers.Authorization.ToString();
            if (!IsBearer(context, InferenceKey))
            {
                return Results.Json(new { error = "inference key required" }, statusCode: 403);
            }

            using var reader = new StreamReader(context.Request.Body);
            stepRequestBody = await reader.ReadToEndAsync().ConfigureAwait(false);
            await RecordRuntimeAuditAsync(
                auditClient,
                runtimeAuditToken!,
                "workflow.step.executed",
                "workflows",
                "execute",
                "run",
                "run-one",
                delegatedHeader).ConfigureAwait(false);
            return Results.Ok(new
            {
                status = "succeeded",
                outputs = new { text = "remote acceptance" },
                diagnostics = Array.Empty<string>(),
            });
        });

        await runtimeApp.StartAsync();

        using var owner = host.CreateClient();
        var (login, csrf) = await LoginAsync(owner);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);

        using var readyRequest = new HttpRequestMessage(HttpMethod.Get, "/api/health/ready");
        readyRequest.Headers.Add("X-CSRF-Token", csrf);
        using var ready = await owner.SendAsync(readyRequest);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);

        var compatibility = new WorkflowStepRuntimeClient(
            new Uri(runtimeUrl),
            InferenceKey,
            httpClient: new HttpClient(runtimeHandler)
            {
                BaseAddress = new Uri(runtimeUrl),
            });
        using var compatibilityClient = compatibility;
        var compatibilityResult = await compatibilityClient.CheckCompatibilityAsync();
        Assert.True(compatibilityResult.Compatible, compatibilityResult.Detail);

        using var verifyRequest = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/settings/providers/local-fake/verify")
        {
            Content = JsonContent.Create(new { }),
        };
        verifyRequest.Headers.Add("X-CSRF-Token", csrf);
        using var verified = await owner.SendAsync(verifyRequest);
        Assert.Equal(HttpStatusCode.OK, verified.StatusCode);
        Assert.Equal("Bearer " + AdminKey, adminAuthorization);
        Assert.False(string.IsNullOrWhiteSpace(delegatedHeader));

        using (var auditEvents = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       "/api/audit/events?eventType=integration.verified&limit=20")))
        {
            var items = auditEvents.RootElement.GetProperty("items").EnumerateArray();
            var runtimeEvent = items.FirstOrDefault(item =>
                item.GetProperty("source").GetProperty("service").GetString()
                == "workflow-runtime");
            Assert.NotEqual(JsonValueKind.Undefined, runtimeEvent.ValueKind);
            var delegation = runtimeEvent.GetProperty("delegation").EnumerateArray().ToArray();
            var delegated = Assert.Single(delegation);
            Assert.Equal("human", delegated.GetProperty("type").GetString());
            Assert.Equal("owner", delegated.GetProperty("name").GetString());
            Assert.DoesNotContain(
                AdminKey,
                runtimeEvent.GetRawText(),
                StringComparison.Ordinal);
        }

        using var issuer = CapabilityTokenIssuer.Ensure(hostData.Path);
        var capability = issuer.Issue(
            "run-one",
            "draft",
            1,
            "project-one",
            "conn-one",
            "chat",
            TimeSpan.FromSeconds(30));
        using var stepHttp = new HttpClient(runtimeHandler)
        {
            BaseAddress = new Uri(runtimeUrl),
        };
        using var stepClient = new WorkflowStepRuntimeClient(
            new Uri(runtimeUrl),
            InferenceKey,
            httpClient: stepHttp);
        var step = await stepClient.ExecuteAsync(new WorkflowStepRequest(
            "run-one",
            "workflow-one",
            "1.0.0",
            "draft",
            "text.generate",
            "1.0.0",
            new Dictionary<string, string> { ["instruction"] = "Write" },
            new Dictionary<string, JsonNode?>
            {
                ["request"] = JsonNode.Parse("""{ "title": "T" }"""),
            },
            "text",
            ServiceKind: "inference:openai",
            Operation: "chat",
            ConnectionId: "conn-one",
            CapabilityToken: capability,
            Attempt: 1,
            ProjectId: "project-one"));
        Assert.True(step.Succeeded, string.Join("; ", step.Diagnostics));
        Assert.Equal("Bearer " + InferenceKey, stepAuthorization);
        Assert.False(string.IsNullOrWhiteSpace(stepRequestBody));

        await VerifyCapabilityInPythonAsync(
            hostData.Path,
            issuer.PublicKeyPath,
            stepRequestBody!);
    }

    private static async Task RecordRuntimeAuditAsync(
        HttpClient auditClient,
        string runtimeToken,
        string eventType,
        string category,
        string action,
        string targetType,
        string targetId,
        string? delegatedHeader)
    {
        var delegation = new List<object>();
        if (!string.IsNullOrWhiteSpace(delegatedHeader))
        {
            var padded = delegatedHeader.Replace('-', '+').Replace('_', '/');
            padded += new string('=', (4 - padded.Length % 4) % 4);
            using var decoded = JsonDocument.Parse(
                Encoding.UTF8.GetString(Convert.FromBase64String(padded)));
            var root = decoded.RootElement;
            var actor = new Dictionary<string, object?>
            {
                ["type"] = root.GetProperty("type").GetString(),
                ["name"] = root.GetProperty("name").GetString(),
            };
            if (root.TryGetProperty("id", out var id)
                && id.ValueKind == JsonValueKind.String)
            {
                actor["id"] = id.GetString();
            }

            delegation.Add(actor);
        }

        var submission = new
        {
            schemaVersion = 1,
            eventId = $"aud_acc_{Guid.NewGuid():N}",
            eventType,
            category,
            occurredAt = DateTimeOffset.UtcNow,
            outcome = "success",
            severity = "info",
            actor = new { type = "service", id = "runtime", name = "workflow-runtime" },
            delegation,
            target = new { type = targetType, id = targetId },
            action,
            metadata = new { remote = true },
            source = new { service = "workflow-runtime" },
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/events")
        {
            Content = JsonContent.Create(submission, options: AuditContract.Json),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", runtimeToken);
        using var response = await auditClient.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task VerifyCapabilityInPythonAsync(
        string hostData,
        string publicKeyPath,
        string requestBody)
    {
        var python = TestPython.FindCryptographyPython();
        Assert.False(
            string.IsNullOrWhiteSpace(python),
            "A Python interpreter with cryptography is required for the remote runtime acceptance test.");
        var bodyPath = Path.Combine(hostData, "acceptance-step-request.json");
        await File.WriteAllTextAsync(bodyPath, requestBody, new UTF8Encoding(false));
        var script = """
            import json, sys
            sys.path.insert(0, sys.argv[1])
            from inference.security.capabilities import WorkflowCapabilityVerifier
            body = json.load(open(sys.argv[3], encoding="utf-8"))
            verifier = WorkflowCapabilityVerifier.from_file(sys.argv[2])
            claims = verifier.verify(
                body["capability_token"],
                run_id=body["run_id"],
                step_id=body["step_id"],
                attempt=body["attempt"],
                project_id=body["project_id"],
                connection_id=body["connection_id"],
                operation=body["operation"],
            )
            assert claims.connection_id == body["connection_id"]
            """;
        var start = new ProcessStartInfo(python!)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(script);
        start.ArgumentList.Add(RepositoryPath("src"));
        start.ArgumentList.Add(publicKeyPath);
        start.ArgumentList.Add(bodyPath);
        using var process = Process.Start(start)!;
        var stdout = await process.StandardOutput.ReadToEndAsync();
        var stderr = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(
            process.ExitCode == 0,
            $"Python capability verifier failed ({process.ExitCode}): {stderr}{stdout}");
    }

    private static bool IsBearer(HttpContext context, string expected)
    {
        var header = context.Request.Headers.Authorization.ToString();
        return string.Equals(header, "Bearer " + expected, StringComparison.Ordinal);
    }

    private static async Task<(HttpResponseMessage Response, string Csrf)> LoginAsync(
        HttpClient client)
    {
        var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { name = "owner", password = "correct horse battery" });
        var csrf = string.Empty;
        if (response.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            foreach (var cookie in cookies)
            {
                var parts = cookie.Split(';', StringSplitOptions.TrimEntries);
                var pair = parts[0].Split('=', 2);
                if (pair.Length == 2 && pair[0] == "sf_csrf")
                {
                    csrf = Uri.UnescapeDataString(pair[1]);
                }
            }
        }

        return (response, csrf);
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

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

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

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"storyforge-remote-acceptance-{Guid.NewGuid():N}");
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
