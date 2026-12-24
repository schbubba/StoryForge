using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.App.Web.Mcp;
using StoryForge.App.Web.Workflows;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;

namespace StoryForge.Tests;

public sealed class OAuthMcpTests
{
    private const string ClientId = "test-client";
    private const string RedirectUri = "http://127.0.0.1:9999/callback";
    private const string Password = "correct horse battery";

    [Fact]
    public async Task OAuth_metadata_advertises_the_mcp_resource_and_authorization_server()
    {
        using var data = new TempDirectory();
        WriteClientConfig(data.Path, ["read", "run"]);
        await SetupOwnerAsync(data.Path);
        await using var server = await StartHostAsync(data.Path);

        using var client = Client(server);
        var resource = Assert.IsType<JsonElement>(
            await client.GetFromJsonAsync<JsonElement>(
                "/.well-known/oauth-protected-resource"));
        var resourcePath = Assert.IsType<JsonElement>(
            await client.GetFromJsonAsync<JsonElement>(
                "/.well-known/oauth-protected-resource/mcp"));
        var authorization = Assert.IsType<JsonElement>(
            await client.GetFromJsonAsync<JsonElement>(
                "/.well-known/oauth-authorization-server"));

        var expectedResource = Issuer(server) + "/mcp";
        foreach (var metadata in new[] { resource, resourcePath })
        {
            Assert.Equal(expectedResource, metadata.GetProperty("resource").GetString());
            Assert.Equal(
                Issuer(server),
                metadata.GetProperty("authorization_servers")[0].GetString());
            Assert.Equal(
                "read,run",
                string.Join(
                    ",",
                    metadata.GetProperty("scopes_supported")
                        .EnumerateArray()
                        .Select(item => item.GetString())));
            Assert.Equal(
                "header",
                metadata.GetProperty("bearer_methods_supported")[0].GetString());
        }

        Assert.Equal(Issuer(server), authorization.GetProperty("issuer").GetString());
        Assert.Equal(
            Issuer(server) + "/oauth/authorize",
            authorization.GetProperty("authorization_endpoint").GetString());
        Assert.Equal(
            Issuer(server) + "/oauth/token",
            authorization.GetProperty("token_endpoint").GetString());
        Assert.Equal(
            Issuer(server) + "/oauth/revoke",
            authorization.GetProperty("revocation_endpoint").GetString());
        Assert.Equal(
            "S256",
            string.Join(
                ",",
                authorization.GetProperty("code_challenge_methods_supported")
                    .EnumerateArray()
                    .Select(item => item.GetString())));
        Assert.Equal(
            "read,run",
            string.Join(
                ",",
                authorization.GetProperty("scopes_supported")
                    .EnumerateArray()
                    .Select(item => item.GetString())));
    }

    [Fact]
    public async Task OAuth_authorization_code_flow_issues_scoped_mcp_token_and_api_rejects_it()
    {
        using var data = new TempDirectory();
        WriteClientConfig(data.Path, ["read", "run"]);
        await SetupOwnerAsync(data.Path);
        await using var server = await StartHostAsync(data.Path);

        var flow = await BeginAuthorizationAsync(server, ["read", "run"], "read");
        using var loginClient = flow.Client;
        var login = await loginClient.PostAsync(
            "/oauth/login",
            Form(new Dictionary<string, string>
            {
                ["response_type"] = "code",
                ["client_id"] = ClientId,
                ["redirect_uri"] = RedirectUri,
                ["code_challenge"] = flow.CodeChallenge,
                ["code_challenge_method"] = "S256",
                ["scope"] = "read",
                ["state"] = "state-123",
                ["resource"] = Issuer(server) + "/mcp",
                ["name"] = "owner",
                ["password"] = Password,
            }));
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        var authorizeLocation = login.Headers.Location!.ToString();
        using var consent = await loginClient.GetAsync(authorizeLocation);
        Assert.Equal(HttpStatusCode.OK, consent.StatusCode);
        var consentHtml = await consent.Content.ReadAsStringAsync();
        Assert.Contains("Test Client", consentHtml, StringComparison.Ordinal);
        Assert.Contains("Local organization", consentHtml, StringComparison.Ordinal);
        Assert.Contains("Read projects, runs and artifacts", consentHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("Create projects", consentHtml, StringComparison.Ordinal);
        var csrf = ExtractCsrf(consentHtml);

        using var approve = await loginClient.PostAsync(
            "/oauth/authorize",
            Form(AuthorizeForm(server, flow, "read", csrf, "approve")));
        Assert.Equal(HttpStatusCode.Redirect, approve.StatusCode);
        var callback = approve.Headers.Location!;
        var callbackQuery = QueryHelpers.ParseQuery(callback.Query);
        Assert.Equal("state-123", callbackQuery["state"].ToString());
        Assert.Equal(Issuer(server), callbackQuery["iss"].ToString());
        var code = callbackQuery["code"].ToString();
        Assert.False(string.IsNullOrWhiteSpace(code));

        using var tokenClient = Client(server);
        using var tokenResponse = await tokenClient.PostAsync(
            "/oauth/token",
            Form(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = RedirectUri,
                ["client_id"] = ClientId,
                ["code_verifier"] = flow.CodeVerifier,
                ["resource"] = Issuer(server) + "/mcp",
            }));
        Assert.Equal(HttpStatusCode.OK, tokenResponse.StatusCode);
        var body = await tokenResponse.Content.ReadFromJsonAsync<JsonElement>();
        var token = body.GetProperty("access_token").GetString();
        Assert.NotNull(token);
        Assert.StartsWith("sf_mcp_", token, StringComparison.Ordinal);
        Assert.Equal("Bearer", body.GetProperty("token_type").GetString());
        Assert.Equal(900, body.GetProperty("expires_in").GetInt32());
        Assert.Equal("read", body.GetProperty("scope").GetString());
        Assert.Equal("no-store", tokenResponse.Headers.CacheControl?.ToString());
        Assert.Contains("no-cache", tokenResponse.Headers.Pragma.ToString());

        using var api = Client(server);
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var apiResponse = await api.GetAsync("/api/projects");
        Assert.Equal(HttpStatusCode.Unauthorized, apiResponse.StatusCode);

        using var replay = await tokenClient.PostAsync(
            "/oauth/token",
            Form(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = RedirectUri,
                ["client_id"] = ClientId,
                ["code_verifier"] = flow.CodeVerifier,
            }));
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
    }

    [Fact]
    public async Task OAuth_viewer_login_does_not_clear_owner_failed_login_lockout()
    {
        using var data = new TempDirectory();
        WriteClientConfig(data.Path, ["read", "run"]);
        await SetupOwnerAsync(data.Path);
        var (salt, hash) = PasswordHash.Create("viewer password 12345");
        new SecurityStore(Path.Combine(data.Path, "app.db"))
            .CreateUserAccount("Viewer", "viewer", salt, hash);
        await using var server = await StartHostAsync(data.Path);
        var flow = await BeginAuthorizationAsync(server, ["read", "run"], "read");
        using var client = flow.Client;

        Dictionary<string, string> LoginForm(string name, string password) => new()
        {
            ["response_type"] = "code",
            ["client_id"] = ClientId,
            ["redirect_uri"] = RedirectUri,
            ["code_challenge"] = flow.CodeChallenge,
            ["code_challenge_method"] = "S256",
            ["scope"] = "read",
            ["state"] = "state-123",
            ["resource"] = Issuer(server) + "/mcp",
            ["name"] = name,
            ["password"] = password,
        };

        for (var attempt = 0; attempt < 4; attempt++)
        {
            using var failed = await client.PostAsync(
                "/oauth/login",
                Form(LoginForm("owner", "wrong password")));
            Assert.Equal(HttpStatusCode.Unauthorized, failed.StatusCode);
        }

        using (var viewerLogin = await client.PostAsync(
                   "/oauth/login",
                   Form(LoginForm("viewer", "viewer password 12345"))))
        {
            Assert.Equal(HttpStatusCode.Redirect, viewerLogin.StatusCode);
        }

        using (var ownerFailedAgain = await client.PostAsync(
                   "/oauth/login",
                   Form(LoginForm("owner", "wrong password"))))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, ownerFailedAgain.StatusCode);
            Assert.Contains(
                "wrong",
                await ownerFailedAgain.Content.ReadAsStringAsync(),
                StringComparison.OrdinalIgnoreCase);
        }

        using var locked = await client.PostAsync(
            "/oauth/login",
            Form(LoginForm("owner", "wrong password")));
        Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode);
        Assert.Contains(
            "Too many",
            await locked.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task OAuth_validates_redirect_scope_consent_csrf_and_pkce_and_consumes_codes()
    {
        using var data = new TempDirectory();
        WriteClientConfig(data.Path, ["read", "run"]);
        await SetupOwnerAsync(data.Path);
        await using var server = await StartHostAsync(data.Path);

        using var anonymous = Client(server);
        var badRedirect = await anonymous.GetAsync(
            AuthorizePath(server, "http://127.0.0.1:9999/other", "read", NewPkce().Challenge));
        Assert.Equal(HttpStatusCode.BadRequest, badRedirect.StatusCode);

        var escapedScope = await anonymous.GetAsync(
            AuthorizePath(server, RedirectUri, "admin", NewPkce().Challenge));
        Assert.Equal(HttpStatusCode.Redirect, escapedScope.StatusCode);
        var escapedQuery = QueryHelpers.ParseQuery(escapedScope.Headers.Location!.Query);
        Assert.Equal("invalid_request", escapedQuery["error"].ToString());
        Assert.False(escapedQuery.ContainsKey("code"));

        var flow = await BeginAuthorizationAsync(server, ["read", "run"], "read");
        using var client = flow.Client;
        using var login = await client.PostAsync(
            "/oauth/login",
            Form(new Dictionary<string, string>
            {
                ["response_type"] = "code",
                ["client_id"] = ClientId,
                ["redirect_uri"] = RedirectUri,
                ["code_challenge"] = flow.CodeChallenge,
                ["code_challenge_method"] = "S256",
                ["scope"] = "read",
                ["state"] = "state-123",
                ["resource"] = Issuer(server) + "/mcp",
                ["name"] = "owner",
                ["password"] = "wrong password",
            }));
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
        Assert.Contains("wrong", await login.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);

        using var goodLogin = await client.PostAsync(
            "/oauth/login",
            Form(new Dictionary<string, string>
            {
                ["response_type"] = "code",
                ["client_id"] = ClientId,
                ["redirect_uri"] = RedirectUri,
                ["code_challenge"] = flow.CodeChallenge,
                ["code_challenge_method"] = "S256",
                ["scope"] = "read",
                ["state"] = "state-123",
                ["resource"] = Issuer(server) + "/mcp",
                ["name"] = "owner",
                ["password"] = Password,
            }));
        Assert.Equal(HttpStatusCode.Redirect, goodLogin.StatusCode);
        using var consent = await client.GetAsync(goodLogin.Headers.Location);
        var consentHtml = await consent.Content.ReadAsStringAsync();
        var csrf = ExtractCsrf(consentHtml);
        var consentOrganizationId = ExtractHidden(consentHtml, "organizationId");
        Assert.Equal(OrganizationIds.LocalOrganization, consentOrganizationId);

        using var wrongOrganization = await client.PostAsync(
            "/oauth/authorize",
            Form(AuthorizeForm(server, flow, "read", csrf, "approve", "org_other")));
        Assert.Equal(HttpStatusCode.Redirect, wrongOrganization.StatusCode);
        Assert.Equal(
            "access_denied",
            QueryHelpers.ParseQuery(wrongOrganization.Headers.Location!.Query)["error"].ToString());

        using var badCsrf = await client.PostAsync(
            "/oauth/authorize",
            Form(AuthorizeForm(server, flow, "read", "wrong-csrf", "approve")));
        Assert.Equal(HttpStatusCode.Forbidden, badCsrf.StatusCode);

        using var deny = await client.PostAsync(
            "/oauth/authorize",
            Form(AuthorizeForm(server, flow, "read", csrf, "deny")));
        Assert.Equal(HttpStatusCode.Redirect, deny.StatusCode);
        Assert.Equal(
            "access_denied",
            QueryHelpers.ParseQuery(deny.Headers.Location!.Query)["error"].ToString());

        using var approve = await client.PostAsync(
            "/oauth/authorize",
            Form(AuthorizeForm(server, flow, "read", csrf, "approve")));
        Assert.Equal(HttpStatusCode.Redirect, approve.StatusCode);
        var code = QueryHelpers.ParseQuery(approve.Headers.Location!.Query)["code"].ToString();

        using var tokenClient = Client(server);
        using var badVerifier = await tokenClient.PostAsync(
            "/oauth/token",
            Form(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = RedirectUri,
                ["client_id"] = ClientId,
                ["code_verifier"] = NewPkce().Verifier,
            }));
        Assert.Equal(HttpStatusCode.BadRequest, badVerifier.StatusCode);

        using var replay = await tokenClient.PostAsync(
            "/oauth/token",
            Form(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = RedirectUri,
                ["client_id"] = ClientId,
                ["code_verifier"] = flow.CodeVerifier,
            }));
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);

        using var unsupported = await tokenClient.PostAsync(
            "/oauth/token",
            Form(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = ClientId,
            }));
        Assert.Equal(HttpStatusCode.BadRequest, unsupported.StatusCode);
    }

    [Fact]
    public async Task Mcp_rejects_missing_expired_revoked_wrong_audience_and_regular_api_tokens()
    {
        using var data = new TempDirectory();
        WriteClientConfig(data.Path, ["read", "run"]);
        await SetupOwnerAsync(data.Path);
        await using var server = await StartHostAsync(data.Path);

        using var anonymous = Client(server);
        using var missing = await anonymous.PostAsync("/mcp", JsonContent.Create(new { }));
        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        Assert.Contains(
            "Bearer resource_metadata=",
            missing.Headers.WwwAuthenticate.ToString(),
            StringComparison.Ordinal);
        Assert.Contains(
            Issuer(server) + "/.well-known/oauth-protected-resource",
            missing.Headers.WwwAuthenticate.ToString(),
            StringComparison.Ordinal);

        var audience = Issuer(server) + "/mcp";
        var valid = CreateMcpToken(
            data.Path,
            audience,
            DateTimeOffset.UtcNow.AddMinutes(15),
            "read");
        using var revokeClient = Client(server);
        using var revoke = await revokeClient.PostAsync(
            "/oauth/revoke",
            Form(new Dictionary<string, string>
            {
                ["token"] = valid,
                ["client_id"] = ClientId,
            }));
        Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);

        var revokedClient = Client(server);
        revokedClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", valid);
        using var revoked = await revokedClient.SendAsync(
            McpRequest(new { jsonrpc = "2.0", id = 1, method = "tools/list" }));
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
        Assert.Contains("error=\"invalid_token\"", revoked.Headers.WwwAuthenticate.ToString());

        var expiredToken = CreateMcpToken(
            data.Path,
            audience,
            DateTimeOffset.UtcNow.AddSeconds(-10),
            "read");
        using var expiredClient = Client(server);
        expiredClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", expiredToken);
        using var expired = await expiredClient.SendAsync(
            McpRequest(new { jsonrpc = "2.0", id = 1, method = "tools/list" }));
        Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
        Assert.Contains("error=\"invalid_token\"", expired.Headers.WwwAuthenticate.ToString());

        var wrongAudienceToken = CreateMcpToken(
            data.Path,
            "https://other.example/mcp",
            DateTimeOffset.UtcNow.AddMinutes(15),
            "read");
        using var wrongAudienceClient = Client(server);
        wrongAudienceClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", wrongAudienceToken);
        using var wrongAudience = await wrongAudienceClient.SendAsync(
            McpRequest(new { jsonrpc = "2.0", id = 1, method = "tools/list" }));
        Assert.Equal(HttpStatusCode.Unauthorized, wrongAudience.StatusCode);

        var regularSecurity = new SecurityService(
            SecurityMode.LocalOwner,
            data.Path,
            "127.0.0.1",
            null,
            null,
            false);
        var regularToken = regularSecurity.CreateToken("regular", ["read"], organizationId: OrganizationIds.LocalOrganization);
        using var regularClient = Client(server);
        regularClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", regularToken.Token);
        using var regular = await regularClient.SendAsync(
            McpRequest(new { jsonrpc = "2.0", id = 1, method = "tools/list" }));
        Assert.Equal(HttpStatusCode.Unauthorized, regular.StatusCode);
    }

    [Fact]
    public async Task Mcp_enforces_protocol_method_accept_version_and_content_type()
    {
        using var data = new TempDirectory();
        WriteClientConfig(data.Path, ["read", "run"]);
        await SetupOwnerAsync(data.Path);
        var secret = "bridge-secret-for-protocol";
        await using var bridge = await FakeMcpBridgeServer.StartAsync(secret);
        await using var server = await StartHostAsync(
            data.Path,
            bridge.BaseAddress.AbsoluteUri,
            secret);
        var token = CreateMcpToken(
            data.Path,
            Issuer(server) + "/mcp",
            DateTimeOffset.UtcNow.AddMinutes(15),
            "read");
        using var client = Client(server);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var get = await client.GetAsync("/mcp");
        Assert.Equal(HttpStatusCode.MethodNotAllowed, get.StatusCode);
        Assert.Equal("POST", get.Content.Headers.Allow.Single());

        using var noVersion = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = JsonContent.Create(new { jsonrpc = "2.0", id = 1, method = "tools/list" }),
        };
        noVersion.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(noVersion)).StatusCode);

        using var noAccept = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = JsonContent.Create(new { jsonrpc = "2.0", id = 1, method = "tools/list" }),
        };
        noAccept.Headers.TryAddWithoutValidation("MCP-Protocol-Version", "2026-07-28");
        Assert.Equal(HttpStatusCode.NotAcceptable, (await client.SendAsync(noAccept)).StatusCode);

        using var wrongContentType = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent("{}", Encoding.UTF8, "text/plain"),
        };
        wrongContentType.Headers.TryAddWithoutValidation("MCP-Protocol-Version", "2026-07-28");
        wrongContentType.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
        Assert.Equal(
            HttpStatusCode.UnsupportedMediaType,
            (await client.SendAsync(wrongContentType)).StatusCode);

        using var crossOrigin = McpRequest(new { jsonrpc = "2.0", id = 1, method = "tools/list" });
        crossOrigin.Headers.TryAddWithoutValidation("Origin", "https://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(crossOrigin)).StatusCode);

        using var ok = await client.SendAsync(
            McpRequest(new { jsonrpc = "2.0", id = 1, method = "tools/list" }));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Single(bridge.Requests);
        Assert.Equal("2026-07-28", ok.Headers.GetValues("MCP-Protocol-Version").Single());
    }

    [Fact]
    public async Task Mcp_bridge_receives_delegation_not_public_token_and_delegation_works_on_api()
    {
        using var data = new TempDirectory();
        WriteClientConfig(data.Path, ["read", "run"]);
        await SetupOwnerAsync(data.Path);
        var secret = "bridge-secret-for-delegation";
        FakeMcpBridgeServer? startedBridge = null;
        await using var bridge = await FakeMcpBridgeServer.StartAsync(
            secret,
            async (context, request) =>
            {
                if (request.Body.Contains("sse", StringComparison.Ordinal))
                {
                    context.Response.ContentType = "text/event-stream";
                    await context.Response.WriteAsync(
                        "event: message\ndata: {\"jsonrpc\":\"2.0\",\"id\":8,\"result\":{\"chunk\":1}}\n\n");
                    await context.Response.Body.FlushAsync();
                    await startedBridge!.SseGate.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    await context.Response.WriteAsync("data: [DONE]\n\n");
                    await context.Response.Body.FlushAsync();
                    return;
                }

                var host = await startedBridge!.HostAddress.Task;
                var fingerprint = await startedBridge.HostFingerprint.Task;
                var handler = new HttpClientHandler
                {
                    ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                        certificate is not null
                        && string.Equals(
                            TlsCertificate.Fingerprint(
                                new System.Security.Cryptography.X509Certificates.X509Certificate2(certificate)),
                            fingerprint,
                            StringComparison.Ordinal),
                };
                using var api = new HttpClient(handler) { BaseAddress = host };
                api.DefaultRequestHeaders.Authorization =
                    new AuthenticationHeaderValue("Bearer", request.Delegation);
                using var apiResponse = await api.GetAsync("/api/projects");
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsJsonAsync(new
                {
                    jsonrpc = "2.0",
                    id = 1,
                    result = new
                    {
                        delegationApiStatus = (int)apiResponse.StatusCode,
                    },
                });
            });
        startedBridge = bridge;
        await using var server = await StartHostAsync(
            data.Path,
            bridge.BaseAddress.AbsoluteUri,
            secret);
        bridge.HostAddress.TrySetResult(server.BaseAddress);
        bridge.HostFingerprint.TrySetResult(server.Fingerprint!);
        var token = CreateMcpToken(
            data.Path,
            Issuer(server) + "/mcp",
            DateTimeOffset.UtcNow.AddMinutes(15),
            "read");
        using var client = Client(server);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var payload = new { jsonrpc = "2.0", id = 7, method = "tools/call", @params = new { name = "list_projects" } };
        using var response = await client.SendAsync(McpRequest(payload));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(200, body.GetProperty("result").GetProperty("delegationApiStatus").GetInt32());

        var captured = Assert.Single(bridge.Requests);
        Assert.Equal(secret, captured.Secret);
        Assert.True(string.IsNullOrEmpty(captured.Authorization));
        Assert.DoesNotContain("sf_mcp_", captured.Delegation, StringComparison.Ordinal);
        Assert.StartsWith("sf_del_", captured.Delegation, StringComparison.Ordinal);
        Assert.Equal("2026-07-28", captured.Protocol);
        Assert.Contains("application/json", captured.Accept, StringComparison.Ordinal);
        Assert.Contains("text/event-stream", captured.Accept, StringComparison.Ordinal);
        Assert.Equal("POST", captured.Method);
        Assert.Equal("/mcp", captured.Path);
        Assert.Contains("list_projects", captured.Body, StringComparison.Ordinal);
        Assert.Contains("application/json", captured.ContentType, StringComparison.Ordinal);

        await Task.Delay(80);
        using var apiAfter = Client(server);
        apiAfter.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", captured.Delegation);
        using var after = await apiAfter.GetAsync("/api/projects");
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);

        using var sseRequest = McpRequest(new
        {
            jsonrpc = "2.0",
            id = 8,
            method = "tools/list",
            @params = new { stream = "sse" },
        });
        using var sseResponse = await client.SendAsync(
            sseRequest,
            HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, sseResponse.StatusCode);
        Assert.Equal("text/event-stream", sseResponse.Content.Headers.ContentType?.MediaType);
        var reader = new StreamReader(await sseResponse.Content.ReadAsStreamAsync());
        var firstLine = await reader.ReadLineAsync();
        Assert.Equal("event: message", firstLine);
        bridge.SseGate.TrySetResult();
        var remainder = await reader.ReadToEndAsync();
        Assert.Contains("data: [DONE]", remainder, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OAuth_token_bound_to_active_organization_works_on_mcp_without_cross_org_access()
    {
        using var data = new TempDirectory();
        WriteClientConfig(data.Path, ["read", "run"]);
        await SetupOwnerAsync(data.Path);
        var secret = "bridge-secret-for-org-binding";
        string projectId = string.Empty;
        string organizationId = string.Empty;
        FakeMcpBridgeServer? startedBridge = null;
        await using var bridge = await FakeMcpBridgeServer.StartAsync(
            secret,
            async (context, request) =>
            {
                var host = await startedBridge!.HostAddress.Task;
                var fingerprint = await startedBridge.HostFingerprint.Task;
                var handler = new HttpClientHandler
                {
                    ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                        certificate is not null
                        && string.Equals(
                            TlsCertificate.Fingerprint(
                                new System.Security.Cryptography.X509Certificates.X509Certificate2(certificate)),
                            fingerprint,
                            StringComparison.Ordinal),
                };
                using var api = new HttpClient(handler) { BaseAddress = host };
                api.DefaultRequestHeaders.Authorization =
                    new AuthenticationHeaderValue("Bearer", request.Delegation);
                using var meResponse = await api.GetAsync("/api/auth/me");
                var me = await meResponse.Content.ReadFromJsonAsync<JsonElement>();
                using var projectResponse = await api.GetAsync($"/api/projects/{projectId}");
                using var listResponse = await api.GetAsync("/api/projects");
                var listBody = await listResponse.Content.ReadAsStringAsync();
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsJsonAsync(new
                {
                    jsonrpc = "2.0",
                    id = 1,
                    result = new
                    {
                        activeOrganizationId = me.GetProperty("activeOrganizationId").GetString(),
                        projectStatus = (int)projectResponse.StatusCode,
                        listStatus = (int)listResponse.StatusCode,
                        listContainsProject = listBody.Contains(projectId, StringComparison.Ordinal),
                    },
                });
            });
        startedBridge = bridge;
        await using var server = await StartHostAsync(
            data.Path,
            bridge.BaseAddress.AbsoluteUri,
            secret);
        bridge.HostAddress.TrySetResult(server.BaseAddress);
        bridge.HostFingerprint.TrySetResult(server.Fingerprint!);

        using (var owner = Client(server))
        {
            using var login = await owner.PostAsJsonAsync(
                "/api/auth/login",
                new { name = "owner", password = Password });
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            var csrf = ReadCsrf(login);
            using var create = new HttpRequestMessage(HttpMethod.Post, "/api/projects")
            {
                Content = JsonContent.Create(new { name = "Local project" }),
            };
            create.Headers.Add("X-CSRF-Token", csrf);
            using var created = await owner.SendAsync(create);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var createdBody = await created.Content.ReadFromJsonAsync<JsonElement>();
            projectId = createdBody.GetProperty("projectId").GetString()!;
            Assert.False(string.IsNullOrWhiteSpace(projectId));
        }

        var store = new SecurityStore(Path.Combine(data.Path, "app.db"));
        var otherOrganization = store.CreateOrganization(
            "Other organization",
            null,
            UserIds.LocalOwner);
        organizationId = otherOrganization.OrganizationId;
        store.SetUserActiveOrganization(UserIds.LocalOwner, organizationId);

        var token = await CompleteOAuthFlowAsync(server, ["read"], "read");
        using var client = Client(server);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(
            McpRequest(new { jsonrpc = "2.0", id = 1, method = "tools/list" }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var result = body.GetProperty("result");
        Assert.Equal(organizationId, result.GetProperty("activeOrganizationId").GetString());
        Assert.Equal(200, result.GetProperty("listStatus").GetInt32());
        Assert.False(result.GetProperty("listContainsProject").GetBoolean());
        Assert.Equal(404, result.GetProperty("projectStatus").GetInt32());
        var captured = Assert.Single(bridge.Requests);
        Assert.StartsWith("sf_del_", captured.Delegation, StringComparison.Ordinal);
        Assert.DoesNotContain(token, captured.Delegation, StringComparison.Ordinal);
        Assert.True(string.IsNullOrEmpty(captured.Authorization));
    }

    [Fact]
    public async Task Read_only_paired_device_session_cannot_authorize_run_scope()
    {
        using var data = new TempDirectory();
        WriteClientConfig(data.Path, ["read", "run"]);
        await SetupOwnerAsync(data.Path);
        await using var server = await StartHostAsync(data.Path);
        var security = new SecurityService(
            SecurityMode.LocalOwner,
            data.Path,
            "127.0.0.1",
            null,
            null,
            false);
        var grant = security.CreateSession(
            "tablet",
            ["read"],
            "device",
            TimeSpan.FromHours(1),
            UserIds.LocalOwner,
            OrganizationIds.LocalOrganization);
        var cookies = $"{SecurityService.SessionCookie}={grant.Token}; "
            + $"{SecurityService.CsrfCookie}={grant.CsrfToken}";
        var pkce = NewPkce();
        using var client = Client(server);

        using var authorize = new HttpRequestMessage(
            HttpMethod.Get,
            AuthorizePath(server, RedirectUri, "run", pkce.Challenge));
        authorize.Headers.Add("Cookie", cookies);
        using var authorizeResponse = await client.SendAsync(authorize);
        Assert.Equal(HttpStatusCode.Redirect, authorizeResponse.StatusCode);
        var authorizeQuery = QueryHelpers.ParseQuery(
            authorizeResponse.Headers.Location!.Query);
        Assert.Equal("access_denied", authorizeQuery["error"].ToString());
        Assert.False(authorizeQuery.ContainsKey("code"));

        using var consent = new HttpRequestMessage(HttpMethod.Post, "/oauth/authorize")
        {
            Content = Form(new Dictionary<string, string>
            {
                ["response_type"] = "code",
                ["client_id"] = ClientId,
                ["redirect_uri"] = RedirectUri,
                ["code_challenge"] = pkce.Challenge,
                ["code_challenge_method"] = "S256",
                ["scope"] = "run",
                ["state"] = "state-123",
                ["resource"] = Issuer(server) + "/mcp",
                ["csrf"] = grant.CsrfToken,
                ["decision"] = "approve",
                ["organizationId"] = OrganizationIds.LocalOrganization,
            }),
        };
        consent.Headers.Add("Cookie", cookies);
        using var consentResponse = await client.SendAsync(consent);
        Assert.Equal(HttpStatusCode.Redirect, consentResponse.StatusCode);
        var consentQuery = QueryHelpers.ParseQuery(
            consentResponse.Headers.Location!.Query);
        Assert.Equal("access_denied", consentQuery["error"].ToString());
        Assert.False(consentQuery.ContainsKey("code"));
    }

    [RequiresMcpPythonFact]
    public async Task Host_auto_start_bridge_serves_oauth_authenticated_tool_call()
    {
        var python = TestPython.FindMcpPython();
        Assert.NotNull(python);

        using var data = new TempDirectory();
        WriteClientConfig(data.Path, ["read", "run"]);
        await SetupOwnerAsync(data.Path);
        await using var server = await StartHostAsync(
            data.Path,
            autoStartBridge: true,
            pythonPath: python!);

        string projectId;
        using (var owner = Client(server))
        {
            using var login = await owner.PostAsJsonAsync(
                "/api/auth/login",
                new { name = "owner", password = Password });
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            var csrf = ReadCsrf(login);
            using var create = new HttpRequestMessage(HttpMethod.Post, "/api/projects")
            {
                Content = JsonContent.Create(new { name = "Auto-start project" }),
            };
            create.Headers.Add("X-CSRF-Token", csrf);
            using var created = await owner.SendAsync(create);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var createdBody = await created.Content.ReadFromJsonAsync<JsonElement>();
            projectId = createdBody.GetProperty("projectId").GetString()!;
        }

        var token = await CompleteOAuthFlowAsync(server, ["read"], "read");
        using var client = Client(server);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            token);
        using var response = await client.SendAsync(
            McpToolCallRequest("list_projects", new { }));
        var payloadText = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == HttpStatusCode.OK,
            $"MCP tool call failed ({response.StatusCode}): {payloadText}");
        Assert.Equal(
            "2026-07-28",
            response.Headers.GetValues("MCP-Protocol-Version").Single());
        Assert.False(response.Headers.Contains("mcp-session-id"));

        using var document = ParseMcpResponse(
            payloadText,
            response.Content.Headers.ContentType?.MediaType);
        var result = document.RootElement.GetProperty("result");
        Assert.False(
            result.TryGetProperty("isError", out var isError)
            && isError.ValueKind == JsonValueKind.True,
            payloadText);
        var toolText = result.GetProperty("content")[0].GetProperty("text").GetString();
        Assert.False(string.IsNullOrWhiteSpace(toolText), payloadText);
        using var projects = JsonDocument.Parse(toolText!);
        Assert.Contains(
            projects.RootElement.EnumerateArray(),
            project => project.GetProperty("projectId").GetString() == projectId
                && project.GetProperty("name").GetString() == "Auto-start project");
    }

    [RequiresMcpPythonFact]
    public async Task Host_backed_mcp_passes_through_organization_scoped_catalog_and_resources()
    {
        var python = TestPython.FindMcpPython();
        Assert.NotNull(python);

        using var data = new TempDirectory();
        WriteClientConfig(data.Path, ["read", "run"]);
        await SetupOwnerAsync(data.Path);
        await using var server = await StartHostAsync(
            data.Path,
            autoStartBridge: true,
            pythonPath: python!);

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var alphaWorkflow = $"mcp-alpha-{suffix}";
        var betaWorkflow = $"mcp-beta-{suffix}";
        var betaDraftOnly = $"mcp-beta-draft-{suffix}";
        string alphaToken;
        string betaToken;
        string betaOrganizationId;

        using (var owner = Client(server))
        {
            var csrf = await LoginAsync(owner, "owner", Password);
            await CreateWorkflowDraftAsync(
                owner,
                csrf,
                alphaWorkflow,
                "Alpha organization workflow",
                publish: true);

            using var createOrganization = await SendJsonAsync(
                owner,
                HttpMethod.Post,
                "/api/organizations",
                new { name = "MCP second organization" },
                csrf);
            Assert.Equal(HttpStatusCode.Created, createOrganization.StatusCode);
            using (var organization = JsonDocument.Parse(
                await createOrganization.Content.ReadAsStringAsync()))
            {
                betaOrganizationId = organization.RootElement
                    .GetProperty("organizationId")
                    .GetString()!;
            }

            Assert.NotEqual(OrganizationIds.LocalOrganization, betaOrganizationId);
            await SwitchActiveOrganizationAsync(owner, csrf, betaOrganizationId);
            await CreateWorkflowDraftAsync(
                owner,
                csrf,
                betaWorkflow,
                "Beta organization workflow",
                publish: true);
            await CreateWorkflowDraftAsync(
                owner,
                csrf,
                betaDraftOnly,
                "Beta draft only",
                publish: false);

            await SwitchActiveOrganizationAsync(
                owner,
                csrf,
                OrganizationIds.LocalOrganization);
            alphaToken = await CompleteOAuthFlowAsync(server, ["read", "run"], "read");
            await SwitchActiveOrganizationAsync(owner, csrf, betaOrganizationId);
            betaToken = await CompleteOAuthFlowAsync(server, ["read", "run"], "read");
            await SwitchActiveOrganizationAsync(
                owner,
                csrf,
                OrganizationIds.LocalOrganization);
            var alphaHostCatalog = await HostJsonAsync(owner, "/api/workflows");

            using var alphaClient = Client(server);
            alphaClient.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", alphaToken);
            var alphaList = await McpToolJsonAsync(
                alphaClient,
                "list_workflows",
                new Dictionary<string, object?>());
            Assert.True(
                JsonNode.DeepEquals(
                    JsonNode.Parse(alphaList.GetRawText()),
                    JsonNode.Parse(alphaHostCatalog.GetRawText())),
                "MCP list_workflows did not match the host catalog for organization A.");
            var alphaPackages = Packages(alphaList);
            Assert.Contains(
                alphaPackages,
                package => PackageId(package) == "example-story"
                    && PackageScope(package) == "installation");
            Assert.Contains(
                alphaPackages,
                package => PackageId(package) == alphaWorkflow
                    && PackageScope(package) == "organization");
            Assert.DoesNotContain(
                alphaPackages,
                package => PackageId(package) == betaWorkflow);
            Assert.DoesNotContain(
                alphaPackages,
                package => PackageId(package) == betaDraftOnly);
            Assert.Equal(
                ExpectedWorkflowResourceUris(alphaPackages),
                await McpResourceUrisAsync(alphaClient));

            var alphaHostDetail = await HostJsonAsync(
                owner,
                $"/api/workflows/{alphaWorkflow}/1.0.0");
            var alphaResource = await McpResourceJsonAsync(
                alphaClient,
                $"storyforge://workflows/{alphaWorkflow}/1.0.0");
            Assert.True(
                JsonNode.DeepEquals(
                    JsonNode.Parse(alphaHostDetail.GetRawText()),
                    JsonNode.Parse(alphaResource.GetRawText())),
                "MCP workflow resource did not match the host workflow detail.");
            Assert.Equal(
                "not_found",
                await McpToolErrorCodeAsync(
                    alphaClient,
                    "get_workflow",
                    new Dictionary<string, object?>
                    {
                        ["workflowId"] = betaWorkflow,
                        ["version"] = "1.0.0",
                    }));
            Assert.Equal(
                "not_found",
                await McpToolErrorCodeAsync(
                    alphaClient,
                    "get_workflow",
                    new Dictionary<string, object?>
                    {
                        ["workflowId"] = betaDraftOnly,
                        ["version"] = "1.0.0",
                    }));
            await AssertMcpResourceNotFoundAsync(
                alphaClient,
                $"storyforge://workflows/{betaWorkflow}/1.0.0");

            await SwitchActiveOrganizationAsync(owner, csrf, betaOrganizationId);
            var betaHostCatalog = await HostJsonAsync(owner, "/api/workflows");

            using var betaClient = Client(server);
            betaClient.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", betaToken);
            var betaList = await McpToolJsonAsync(
                betaClient,
                "list_workflows",
                new Dictionary<string, object?>());
            Assert.True(
                JsonNode.DeepEquals(
                    JsonNode.Parse(betaList.GetRawText()),
                    JsonNode.Parse(betaHostCatalog.GetRawText())),
                "MCP list_workflows did not match the host catalog for organization B.");
            var betaPackages = Packages(betaList);
            Assert.Contains(
                betaPackages,
                package => PackageId(package) == "example-story"
                    && PackageScope(package) == "installation");
            Assert.Contains(
                betaPackages,
                package => PackageId(package) == betaWorkflow
                    && PackageScope(package) == "organization");
            Assert.DoesNotContain(
                betaPackages,
                package => PackageId(package) == alphaWorkflow);
            Assert.DoesNotContain(
                betaPackages,
                package => PackageId(package) == betaDraftOnly);
            Assert.Equal(
                ExpectedWorkflowResourceUris(betaPackages),
                await McpResourceUrisAsync(betaClient));
            Assert.Equal(
                "not_found",
                await McpToolErrorCodeAsync(
                    betaClient,
                    "get_workflow",
                    new Dictionary<string, object?>
                    {
                        ["workflowId"] = alphaWorkflow,
                        ["version"] = "1.0.0",
                    }));
            await AssertMcpResourceNotFoundAsync(
                betaClient,
                $"storyforge://workflows/{alphaWorkflow}/1.0.0");

            var alphaAgain = await McpToolJsonAsync(
                alphaClient,
                "list_workflows",
                new Dictionary<string, object?>());
            Assert.True(
                JsonNode.DeepEquals(
                    JsonNode.Parse(alphaAgain.GetRawText()),
                    JsonNode.Parse(alphaHostCatalog.GetRawText())),
                "Organization A catalog changed after an organization B request.");
        }
    }

    [Fact]
    public void Auto_start_bridge_builds_a_minimal_environment_without_host_secrets()
    {
        var start = PythonMcpBridgeProcess.BuildStartInfo(
            "fake-python",
            "https://127.0.0.1:5180",
            "data",
            5555,
            "bridge-secret",
            new Dictionary<string, string?>
            {
                ["PATH"] = "/usr/bin",
                ["HOME"] = "/home/tester",
                ["STORYFORGE__INFERENCE__BEARERTOKEN"] = "runtime-admin-secret",
                ["STORYFORGE_CERT_PASSWORD"] = "certificate-secret",
                ["INFERENCE_AUTH_BOOTSTRAP_TOKEN"] = "bootstrap-secret",
                ["STORYFORGE_MCP_TOKEN"] = "stdio-secret",
                ["STORYFORGE_MCP_BRIDGE_SECRET"] = "old-bridge-secret",
            });

        Assert.Equal("https://127.0.0.1:5180", start.Environment["STORYFORGE_MCP_HOST_URL"]);
        Assert.Equal("bridge-secret", start.Environment["STORYFORGE_MCP_BRIDGE_SECRET"]);
        Assert.Equal("/usr/bin", start.Environment["PATH"]);
        Assert.Equal("/home/tester", start.Environment["HOME"]);
        Assert.False(start.Environment.ContainsKey("STORYFORGE__INFERENCE__BEARERTOKEN"));
        Assert.False(start.Environment.ContainsKey("STORYFORGE_CERT_PASSWORD"));
        Assert.False(start.Environment.ContainsKey("INFERENCE_AUTH_BOOTSTRAP_TOKEN"));
        Assert.False(start.Environment.ContainsKey("STORYFORGE_MCP_TOKEN"));
        Assert.Equal("bridge-secret", start.Environment["STORYFORGE_MCP_BRIDGE_SECRET"]);
        Assert.Contains("--bridge", start.ArgumentList);
    }

    [Fact]
    public async Task Mcp_enforces_rate_limit_body_limit_timeout_and_bridge_availability()
    {
        using var data = new TempDirectory();
        WriteClientConfig(data.Path, ["read", "run"]);
        await SetupOwnerAsync(data.Path);

        var secret = "bridge-secret-for-limits";
        await using (var bridge = await FakeMcpBridgeServer.StartAsync(secret))
        await using (var server = await StartHostAsync(
                         data.Path,
                         bridge.BaseAddress.AbsoluteUri,
                         secret,
                         rateLimitPerMinute: 1))
        {
            var token = CreateMcpToken(
                data.Path,
                Issuer(server) + "/mcp",
                DateTimeOffset.UtcNow.AddMinutes(15),
                "read");
            using var client = Client(server);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var first = await client.SendAsync(McpRequest(new { jsonrpc = "2.0", id = 1, method = "tools/list" }));
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            using var second = await client.SendAsync(McpRequest(new { jsonrpc = "2.0", id = 2, method = "tools/list" }));
            Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
            Assert.Equal("60", second.Headers.RetryAfter?.ToString());
        }

        await using (var bridge = await FakeMcpBridgeServer.StartAsync(secret))
        await using (var server = await StartHostAsync(
                         data.Path,
                         bridge.BaseAddress.AbsoluteUri,
                         secret,
                         maxRequestBodyBytes: 32))
        {
            var token = CreateMcpToken(
                data.Path,
                Issuer(server) + "/mcp",
                DateTimeOffset.UtcNow.AddMinutes(15),
                "read");
            using var client = Client(server);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var tooLarge = await client.SendAsync(
                McpRequest(new { jsonrpc = "2.0", id = 1, method = "tools/list", padding = new string('x', 100) }));
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
        }

        await using (var bridge = await FakeMcpBridgeServer.StartAsync(
                         secret,
                         async (context, _) =>
                         {
                             await Task.Delay(1500, context.RequestAborted);
                             context.Response.ContentType = "application/json";
                             await context.Response.WriteAsync("{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{}}");
                         }))
        await using (var server = await StartHostAsync(
                         data.Path,
                         bridge.BaseAddress.AbsoluteUri,
                         secret,
                         timeout: TimeSpan.FromMilliseconds(150)))
        {
            var token = CreateMcpToken(
                data.Path,
                Issuer(server) + "/mcp",
                DateTimeOffset.UtcNow.AddMinutes(15),
                "read");
            using var client = Client(server);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var timedOut = await client.SendAsync(
                McpRequest(new { jsonrpc = "2.0", id = 1, method = "tools/list" }));
            Assert.Equal(HttpStatusCode.GatewayTimeout, timedOut.StatusCode);
        }

        await using (var server = await StartHostAsync(data.Path))
        {
            var token = CreateMcpToken(
                data.Path,
                Issuer(server) + "/mcp",
                DateTimeOffset.UtcNow.AddMinutes(15),
                "read");
            using var client = Client(server);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var unavailable = await client.SendAsync(
                McpRequest(new { jsonrpc = "2.0", id = 1, method = "tools/list" }));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        }
    }

    [Fact]
    public async Task Mcp_request_and_denials_are_audited()
    {
        using var data = new TempDirectory();
        WriteClientConfig(data.Path, ["read", "run"]);
        await SetupOwnerAsync(data.Path);
        var secret = "bridge-secret-for-audit";
        await using var bridge = await FakeMcpBridgeServer.StartAsync(secret);
        await using var server = await StartHostAsync(
            data.Path,
            bridge.BaseAddress.AbsoluteUri,
            secret);
        var token = CreateMcpToken(
            data.Path,
            Issuer(server) + "/mcp",
            DateTimeOffset.UtcNow.AddMinutes(15),
            "read");
        using var client = Client(server);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var ok = await client.SendAsync(
            McpRequest(new { jsonrpc = "2.0", id = 1, method = "tools/list" }));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        using var anonymous = Client(server);
        using var denied = await anonymous.SendAsync(
            McpRequest(new { jsonrpc = "2.0", id = 2, method = "tools/list" }));
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);

        var auditPath = Path.Combine(data.Path, "audit.db");
        Assert.True(WaitForAudit(auditPath, "mcp.request", 2), "Expected two MCP audit events.");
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
        using var response = await client.PostAsJsonAsync(
            "/api/auth/setup",
            new { token = local.SetupToken, name = "owner", password = Password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static Task<WebServerHandle> StartHostAsync(
        string data,
        string? bridgeBaseAddress = null,
        string? bridgeSecret = null,
        int rateLimitPerMinute = 120,
        long maxRequestBodyBytes = 1024 * 1024,
        TimeSpan? timeout = null,
        bool autoStartBridge = false,
        string? pythonPath = null) =>
        new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            Mode = SecurityMode.Network,
            CreateCertificate = true,
            DataDirectory = data,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data, "no-ui"),
            McpBridgeBaseAddress = bridgeBaseAddress,
            McpBridgeSecret = bridgeSecret,
            McpPythonPath = pythonPath,
            McpAutoStartBridge = autoStartBridge,
            McpRateLimitPerMinute = rateLimitPerMinute,
            McpMaxRequestBodyBytes = maxRequestBodyBytes,
            McpRequestTimeout = timeout ?? TimeSpan.FromSeconds(10),
        });

    private sealed class RequiresMcpPythonFactAttribute : FactAttribute
    {
        public RequiresMcpPythonFactAttribute()
        {
            if (TestPython.FindMcpPython() is null)
            {
                Skip = "A Python runtime with the MCP dependencies is not available.";
            }
        }
    }

    private static async Task<AuthorizationFlow> BeginAuthorizationAsync(
        WebServerHandle server,
        string[] clientScopes,
        string requestedScope)
    {
        var pkce = NewPkce();
        var client = Client(server);
        using var response = await client.GetAsync(
            AuthorizePath(server, RedirectUri, requestedScope, pkce.Challenge));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Sign in", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        return new AuthorizationFlow(
            client,
            pkce.Verifier,
            pkce.Challenge,
            requestedScope,
            RedirectUri);
    }

    private static Dictionary<string, string> AuthorizeFields(
        WebServerHandle server,
        AuthorizationFlow flow,
        string scope) => new()
    {
        ["response_type"] = "code",
        ["client_id"] = ClientId,
        ["redirect_uri"] = flow.RedirectUri,
        ["code_challenge"] = flow.CodeChallenge,
        ["code_challenge_method"] = "S256",
        ["scope"] = scope,
        ["state"] = "state-123",
        ["resource"] = Issuer(server) + "/mcp",
    };

    private static Dictionary<string, string> AuthorizeForm(
        WebServerHandle server,
        AuthorizationFlow flow,
        string scope,
        string csrf,
        string decision,
        string organizationId = OrganizationIds.LocalOrganization) => new(AuthorizeFields(server, flow, scope))
    {
        ["csrf"] = csrf,
        ["decision"] = decision,
        ["organizationId"] = organizationId,
    };

    private static async Task<string> CompleteOAuthFlowAsync(
        WebServerHandle server,
        string[] clientScopes,
        string requestedScope)
    {
        var flow = await BeginAuthorizationAsync(server, clientScopes, requestedScope);
        using var client = flow.Client;
        using var login = await client.PostAsync(
            "/oauth/login",
            Form(new Dictionary<string, string>
            {
                ["response_type"] = "code",
                ["client_id"] = ClientId,
                ["redirect_uri"] = RedirectUri,
                ["code_challenge"] = flow.CodeChallenge,
                ["code_challenge_method"] = "S256",
                ["scope"] = requestedScope,
                ["state"] = "state-123",
                ["resource"] = Issuer(server) + "/mcp",
                ["name"] = "owner",
                ["password"] = Password,
            }));
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        using var consent = await client.GetAsync(login.Headers.Location);
        Assert.Equal(HttpStatusCode.OK, consent.StatusCode);
        var html = await consent.Content.ReadAsStringAsync();
        var csrf = ExtractCsrf(html);
        var organizationId = ExtractHidden(html, "organizationId");
        using var approve = await client.PostAsync(
            "/oauth/authorize",
            Form(AuthorizeForm(server, flow, requestedScope, csrf, "approve", organizationId)));
        Assert.Equal(HttpStatusCode.Redirect, approve.StatusCode);
        var code = QueryHelpers.ParseQuery(approve.Headers.Location!.Query)["code"].ToString();
        Assert.False(string.IsNullOrWhiteSpace(code));
        using var tokenClient = Client(server);
        using var tokenResponse = await tokenClient.PostAsync(
            "/oauth/token",
            Form(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = RedirectUri,
                ["client_id"] = ClientId,
                ["code_verifier"] = flow.CodeVerifier,
                ["resource"] = Issuer(server) + "/mcp",
            }));
        Assert.Equal(HttpStatusCode.OK, tokenResponse.StatusCode);
        var body = await tokenResponse.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("access_token").GetString()!;
    }

    private static string AuthorizePath(
        WebServerHandle server,
        string redirectUri,
        string scope,
        string challenge)
    {
        var query = new Dictionary<string, string?>
        {
            ["response_type"] = "code",
            ["client_id"] = ClientId,
            ["redirect_uri"] = redirectUri,
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
            ["scope"] = scope,
            ["state"] = "state-123",
            ["resource"] = Issuer(server) + "/mcp",
        };
        return QueryHelpers.AddQueryString("/oauth/authorize", query!);
    }

    private static (string Verifier, string Challenge) NewPkce()
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(48));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return (verifier, challenge);
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static void WriteClientConfig(string data, string[] scopes)
    {
        var json = JsonSerializer.Serialize(new
        {
            clients = new[]
            {
                new
                {
                    clientId = ClientId,
                    clientName = "Test Client",
                    redirectUris = new[] { RedirectUri },
                    scopes,
                },
            },
        });
        File.WriteAllText(Path.Combine(data, OAuthClientRegistry.FileName), json);
    }

    private static string CreateMcpToken(
        string data,
        string audience,
        DateTimeOffset expiresAt,
        params string[] scopes)
    {
        var raw = "sf_mcp_" + Base64Url(RandomNumberGenerator.GetBytes(32));
        var now = DateTimeOffset.UtcNow;
        var store = new SecurityStore(Path.Combine(data, "app.db"));
        store.CreateMcpToken(
            new McpTokenRecord(
                Guid.NewGuid().ToString("N")[..16],
                "Test Client",
                raw[..11],
                ClientId,
                UserIds.LocalOwner,
                OrganizationIds.LocalOrganization,
                scopes,
                audience,
                now,
                expiresAt,
                null,
                null),
            PasswordHash.Hash(raw));
        return raw;
    }

    private static string Issuer(WebServerHandle server) =>
        $"{server.BaseAddress.Scheme}://{server.BaseAddress.Authority}";

    private static FormUrlEncodedContent Form(Dictionary<string, string> values) =>
        new(values);

    private static HttpRequestMessage McpRequest(object payload)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = JsonContent.Create(payload),
        };
        message.Headers.TryAddWithoutValidation("MCP-Protocol-Version", "2026-07-28");
        message.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
        return message;
    }

    private static HttpRequestMessage McpToolCallRequest(string name, object arguments)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = JsonContent.Create(new Dictionary<string, object?>
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 1,
                ["method"] = "tools/call",
                ["params"] = new Dictionary<string, object?>
                {
                    ["name"] = name,
                    ["arguments"] = arguments,
                    ["_meta"] = new Dictionary<string, object?>
                    {
                        ["io.modelcontextprotocol/protocolVersion"] = "2026-07-28",
                        ["io.modelcontextprotocol/clientCapabilities"] =
                            new Dictionary<string, object?>(),
                    },
                },
            }),
        };
        message.Headers.TryAddWithoutValidation("MCP-Protocol-Version", "2026-07-28");
        message.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
        message.Headers.TryAddWithoutValidation("Mcp-Method", "tools/call");
        message.Headers.TryAddWithoutValidation("Mcp-Name", name);
        return message;
    }

    private static JsonDocument ParseMcpResponse(string content, string? mediaType)
    {
        if (!string.Equals(mediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase))
        {
            return JsonDocument.Parse(content);
        }

        var data = content
            .Split('\n')
            .Select(line => line.TrimEnd('\r').Trim())
            .First(line => line.StartsWith("data: ", StringComparison.Ordinal));
        return JsonDocument.Parse(data["data: ".Length..]);
    }

    private static HttpClient Client(WebServerHandle server)
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
            AllowAutoRedirect = false,
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null
                && string.Equals(
                    TlsCertificate.Fingerprint(
                        new System.Security.Cryptography.X509Certificates.X509Certificate2(certificate)),
                    server.Fingerprint,
                    StringComparison.Ordinal),
        };
        return new HttpClient(handler) { BaseAddress = server.BaseAddress };
    }

    private static string ExtractCsrf(string html) =>
        ExtractHidden(html, "csrf");

    private static string ExtractHidden(string html, string name)
    {
        var match = Regex.Match(
            html,
            $"name=\"{Regex.Escape(name)}\" value=\"([^\"]+)\"",
            RegexOptions.CultureInvariant);
        Assert.True(match.Success, $"The consent form did not include the {name} field.");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    private static string ReadCsrf(HttpResponseMessage response)
    {
        var cookie = response.Headers
            .GetValues("Set-Cookie")
            .SelectMany(value => value.Split(','))
            .First(value => value.TrimStart().StartsWith(
                $"{SecurityService.CsrfCookie}=",
                StringComparison.Ordinal));
        var pair = cookie.TrimStart().Split(';')[0];
        return pair[(pair.IndexOf('=') + 1)..];
    }

    private static bool WaitForAudit(string path, string eventType, int count)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(3);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (File.Exists(path))
            {
                try
                {
                    using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                        $"Data Source={path}");
                    connection.Open();
                    using var command = connection.CreateCommand();
                    command.CommandText =
                        "SELECT COUNT(*) FROM audit_events WHERE event_type = $type";
                    command.Parameters.AddWithValue("$type", eventType);
                    if (Convert.ToInt32(command.ExecuteScalar()) >= count)
                    {
                        return true;
                    }
                }
                catch (Microsoft.Data.Sqlite.SqliteException)
                {
                }
            }

            Thread.Sleep(50);
        }

        return false;
    }

    private static async Task<string> LoginAsync(
        HttpClient client,
        string name,
        string password)
    {
        using var login = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { name, password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        return ReadCsrf(login);
    }

    private static async Task<HttpResponseMessage> SendJsonAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string csrf)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("X-CSRF-Token", csrf);
        return await client.SendAsync(request);
    }

    private static async Task SwitchActiveOrganizationAsync(
        HttpClient client,
        string csrf,
        string organizationId)
    {
        using var response = await SendJsonAsync(
            client,
            HttpMethod.Put,
            "/api/organizations/active",
            new { organizationId },
            csrf);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task CreateWorkflowDraftAsync(
        HttpClient client,
        string csrf,
        string workflowId,
        string description,
        bool publish)
    {
        using var create = await SendJsonAsync(
            client,
            HttpMethod.Post,
            "/api/workflow-builder/drafts",
            new { template = "text-generation" },
            csrf);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var draft = await create.Content.ReadFromJsonAsync<WorkflowBuilderDraftDto>(
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(draft);
        using var update = await SendJsonAsync(
            client,
            HttpMethod.Put,
            $"/api/workflow-builder/drafts/{draft!.DraftId}",
            ToContent(draft) with
            {
                Id = workflowId,
                Version = "1.0.0",
                Description = description,
            },
            csrf);
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        if (!publish)
        {
            return;
        }

        using var published = await SendJsonAsync(
            client,
            HttpMethod.Post,
            $"/api/workflow-builder/drafts/{draft.DraftId}/publish",
            null,
            csrf);
        Assert.Equal(HttpStatusCode.Created, published.StatusCode);
    }

    private static WorkflowBuilderDraftContentDto ToContent(WorkflowBuilderDraftDto draft) =>
        new(
            draft.Schema,
            draft.Id,
            draft.Name,
            draft.Version,
            draft.Description,
            draft.Category,
            draft.Subcategory,
            draft.Metadata,
            draft.RequiredCapabilities,
            draft.Inputs,
            draft.Outputs,
            draft.Models,
            draft.Steps);

    private static async Task<JsonElement> HostJsonAsync(HttpClient client, string path)
    {
        var text = await client.GetStringAsync(path);
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static JsonElement[] Packages(JsonElement catalog) =>
        catalog.GetProperty("packages")
            .EnumerateArray()
            .Select(package => package.Clone())
            .ToArray();

    private static string PackageId(JsonElement package) =>
        package.GetProperty("id").GetString()!;

    private static string PackageScope(JsonElement package) =>
        package.GetProperty("scope").GetString()!;

    private static string[] ExpectedWorkflowResourceUris(JsonElement[] packages) =>
        packages
            .Select(package => $"storyforge://workflows/"
                + $"{Uri.EscapeDataString(PackageId(package))}/"
                + $"{Uri.EscapeDataString(package.GetProperty("version").GetString()!)}")
            .OrderBy(uri => uri, StringComparer.Ordinal)
            .ToArray();

    private static async Task<JsonElement> SendMcpRequestAsync(
        HttpClient client,
        string method,
        Dictionary<string, object?> parameters,
        string? name = null)
    {
        parameters["_meta"] = new Dictionary<string, object?>
        {
            ["io.modelcontextprotocol/protocolVersion"] = "2026-07-28",
            ["io.modelcontextprotocol/clientCapabilities"] =
                new Dictionary<string, object?>(),
        };
        var payload = new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 1,
            ["method"] = method,
            ["params"] = parameters,
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = JsonContent.Create(payload),
        };
        request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", "2026-07-28");
        request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
        request.Headers.TryAddWithoutValidation("Mcp-Method", method);
        if (!string.IsNullOrWhiteSpace(name))
        {
            request.Headers.TryAddWithoutValidation("Mcp-Name", name);
        }

        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == HttpStatusCode.OK,
            $"MCP {method} failed ({response.StatusCode}): {text}");
        using var document = ParseMcpResponse(
            text,
            response.Content.Headers.ContentType?.MediaType);
        return document.RootElement.Clone();
    }

    private static async Task<JsonElement> McpToolJsonAsync(
        HttpClient client,
        string name,
        Dictionary<string, object?> arguments)
    {
        var response = await SendMcpRequestAsync(
            client,
            "tools/call",
            new Dictionary<string, object?>
            {
                ["name"] = name,
                ["arguments"] = arguments,
            },
            name);
        var result = response.GetProperty("result");
        Assert.False(
            result.TryGetProperty("isError", out var isError)
                && isError.ValueKind == JsonValueKind.True,
            response.GetRawText());
        var text = result.GetProperty("content")[0].GetProperty("text").GetString();
        Assert.False(string.IsNullOrWhiteSpace(text), response.GetRawText());
        using var document = JsonDocument.Parse(text!);
        return document.RootElement.Clone();
    }

    private static async Task<string> McpToolErrorCodeAsync(
        HttpClient client,
        string name,
        Dictionary<string, object?> arguments)
    {
        var response = await SendMcpRequestAsync(
            client,
            "tools/call",
            new Dictionary<string, object?>
            {
                ["name"] = name,
                ["arguments"] = arguments,
            },
            name);
        var result = response.GetProperty("result");
        Assert.True(
            result.TryGetProperty("isError", out var isError)
                && isError.ValueKind == JsonValueKind.True,
            response.GetRawText());
        var text = result.GetProperty("content")[0].GetProperty("text").GetString();
        using var document = JsonDocument.Parse(text!);
        return document.RootElement.GetProperty("code").GetString()!;
    }

    private static async Task<string[]> McpResourceUrisAsync(HttpClient client)
    {
        var response = await SendMcpRequestAsync(
            client,
            "resources/list",
            new Dictionary<string, object?>());
        return response.GetProperty("result")
            .GetProperty("resources")
            .EnumerateArray()
            .Select(resource => resource.GetProperty("uri").GetString()!)
            .OrderBy(uri => uri, StringComparer.Ordinal)
            .ToArray();
    }

    private static async Task<JsonElement> McpResourceJsonAsync(
        HttpClient client,
        string uri)
    {
        var response = await SendMcpRequestAsync(
            client,
            "resources/read",
            new Dictionary<string, object?> { ["uri"] = uri },
            uri);
        Assert.False(response.TryGetProperty("error", out _), response.GetRawText());
        var text = response.GetProperty("result")
            .GetProperty("contents")[0]
            .GetProperty("text")
            .GetString();
        Assert.False(string.IsNullOrWhiteSpace(text), response.GetRawText());
        using var document = JsonDocument.Parse(text!);
        return document.RootElement.Clone();
    }

    private static async Task AssertMcpResourceNotFoundAsync(
        HttpClient client,
        string uri)
    {
        var response = await SendMcpRequestAsync(
            client,
            "resources/read",
            new Dictionary<string, object?> { ["uri"] = uri },
            uri);
        Assert.True(response.TryGetProperty("error", out var error), response.GetRawText());
        Assert.Equal(
            "not_found",
            error.GetProperty("data").GetProperty("code").GetString());
    }

    private static string RepositoryPath(string relative)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(
            directory?.FullName ?? throw new InvalidOperationException("Repository root was not found."),
            relative);
    }

    private sealed record AuthorizationFlow(
        HttpClient Client,
        string CodeVerifier,
        string CodeChallenge,
        string Scope,
        string RedirectUri);

    private sealed record CapturedBridgeRequest(
        string Method,
        string Path,
        string Body,
        string Secret,
        string Delegation,
        string Authorization,
        string Protocol,
        string Accept,
        string ContentType);

    private sealed class FakeMcpBridgeServer : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private FakeMcpBridgeServer(WebApplication app, string secret)
        {
            _app = app;
            Secret = secret;
        }

        public string Secret { get; }

        public Uri BaseAddress { get; private set; } = new("http://127.0.0.1:1");

        public ConcurrentQueue<CapturedBridgeRequest> Requests { get; } = new();

        public TaskCompletionSource<Uri> HostAddress { get; } = new();

        public TaskCompletionSource<string> HostFingerprint { get; } = new();

        public TaskCompletionSource SseGate { get; } = new();

        public static async Task<FakeMcpBridgeServer> StartAsync(
            string secret,
            Func<HttpContext, CapturedBridgeRequest, Task>? handler = null)
        {
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
            {
                Args = Array.Empty<string>(),
                ApplicationName = "StoryForge.Tests.FakeMcpBridge",
            });
            builder.WebHost.ConfigureKestrel(kestrel =>
                kestrel.Listen(IPAddress.Loopback, 0));
            var app = builder.Build();
            var bridge = new FakeMcpBridgeServer(app, secret);
            app.MapPost("/mcp", async context =>
            {
                var body = await new StreamReader(context.Request.Body).ReadToEndAsync();
                var captured = new CapturedBridgeRequest(
                    context.Request.Method,
                    context.Request.Path.Value ?? string.Empty,
                    body,
                    context.Request.Headers[McpBridgeHeaders.Secret].ToString(),
                    context.Request.Headers[McpBridgeHeaders.Delegation].ToString(),
                    context.Request.Headers.Authorization.ToString(),
                    context.Request.Headers["MCP-Protocol-Version"].ToString(),
                    context.Request.Headers.Accept.ToString(),
                    context.Request.ContentType ?? string.Empty);
                if (!string.Equals(captured.Secret, secret, StringComparison.Ordinal)
                    || string.IsNullOrWhiteSpace(captured.Delegation))
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return;
                }

                bridge.Requests.Enqueue(captured);
                if (handler is not null)
                {
                    await handler(context, captured);
                    return;
                }

                if (captured.Body.Contains("sse", StringComparison.Ordinal))
                {
                    context.Response.ContentType = "text/event-stream";
                    await context.Response.WriteAsync(
                        "event: message\ndata: {\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"chunk\":1}}\n\n");
                    await context.Response.Body.FlushAsync();
                    await bridge.SseGate.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    await context.Response.WriteAsync("data: [DONE]\n\n");
                    await context.Response.Body.FlushAsync();
                    return;
                }

                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(
                    "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"surface\":\"tools/list\"}}");
            });
            await app.StartAsync();
            var addresses = app.Services
                .GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!
                .Addresses;
            bridge.BaseAddress = new Uri(addresses.First());
            return bridge;
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-oauth-mcp-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
