using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using StoryForge.App.Security;
using StoryForge.App.Web;

namespace StoryForge.Tests;

/// <summary>Workflow builder mutations follow RBAC permissions and route policy.</summary>
public sealed class WorkflowBuilderRbacTests
{
    [Fact]
    public void Builder_permission_is_assigned_to_owner_administrator_and_manager()
    {
        Assert.Contains(
            RbacPermissions.WorkflowWrite,
            RbacPermissions.All);
        Assert.Contains(
            RbacPermissions.WorkflowWrite,
            RbacCatalog.PermissionsForRole(RbacRoles.Owner));
        Assert.Contains(
            RbacPermissions.WorkflowWrite,
            RbacCatalog.PermissionsForRole(RbacRoles.Administrator));
        Assert.Contains(
            RbacPermissions.WorkflowWrite,
            RbacCatalog.PermissionsForRole(RbacRoles.Manager));
        Assert.DoesNotContain(
            RbacPermissions.WorkflowWrite,
            RbacCatalog.PermissionsForRole(RbacRoles.Contributor));
        Assert.DoesNotContain(
            RbacPermissions.WorkflowWrite,
            RbacCatalog.PermissionsForRole(RbacRoles.Viewer));
    }

    [Fact]
    public void Workflow_and_builder_routes_have_explicit_rbac_policies()
    {
        foreach (var (method, pattern, permission, kind) in new[]
        {
            ("GET", "/api/workflows", RbacPermissions.WorkflowRead, RbacScopeKind.ActiveOrganization),
            ("GET", "/api/workflows/{id}/{version}", RbacPermissions.WorkflowRead, RbacScopeKind.AnyOrganization),
            ("GET", "/api/workflows/{id}/{version}/export", RbacPermissions.WorkflowRead, RbacScopeKind.AnyOrganization),
            ("POST", "/api/workflows/validate", RbacPermissions.WorkflowRead, RbacScopeKind.ActiveOrganization),
            ("GET", "/api/workflow-contracts", RbacPermissions.WorkflowRead, RbacScopeKind.ActiveOrganization),
            ("GET", "/api/workflow-builder/templates", RbacPermissions.WorkflowRead, RbacScopeKind.ActiveOrganization),
            ("GET", "/api/workflow-builder/drafts", RbacPermissions.WorkflowRead, RbacScopeKind.ActiveOrganization),
            ("POST", "/api/workflow-builder/drafts", RbacPermissions.WorkflowWrite, RbacScopeKind.ActiveOrganization),
            ("GET", "/api/workflow-builder/drafts/{draftId}", RbacPermissions.WorkflowRead, RbacScopeKind.ActiveOrganization),
            ("PUT", "/api/workflow-builder/drafts/{draftId}", RbacPermissions.WorkflowWrite, RbacScopeKind.ActiveOrganization),
            ("DELETE", "/api/workflow-builder/drafts/{draftId}", RbacPermissions.WorkflowWrite, RbacScopeKind.ActiveOrganization),
            ("POST", "/api/workflow-builder/drafts/{draftId}/validate", RbacPermissions.WorkflowRead, RbacScopeKind.ActiveOrganization),
            ("GET", "/api/workflow-builder/drafts/{draftId}/export", RbacPermissions.WorkflowRead, RbacScopeKind.ActiveOrganization),
            ("POST", "/api/workflow-builder/drafts/{draftId}/publish", RbacPermissions.WorkflowWrite, RbacScopeKind.ActiveOrganization),
            ("POST", "/api/workflow-builder/import", RbacPermissions.WorkflowWrite, RbacScopeKind.ActiveOrganization),
            ("GET", "/api/workflow-builder/versions/{id}", RbacPermissions.WorkflowRead, RbacScopeKind.ActiveOrganization),
            ("POST", "/api/workflow-builder/drafts/{draftId}/test", RbacPermissions.WorkflowExecute, RbacScopeKind.AnyOrganization),
        })
        {
            Assert.True(
                RbacRoutePolicy.TryGetRequirement(method, pattern, out var requirement),
                $"{method} {pattern}");
            Assert.Equal(permission, requirement.Permission);
            Assert.Equal(kind, requirement.Kind);
        }
    }

    [Fact]
    public async Task Read_only_token_cannot_create_or_publish_builder_drafts()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await new WebCommand().StartAsync(
            NetworkOptions(data.Path) with { CreateCertificate = true });
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner);
        var readToken = await CreateTokenAsync(owner, csrf, ["read"]);

        using var read = Client(server);
        read.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", readToken);
        using (var templates = await read.GetAsync("/api/workflow-builder/templates"))
        {
            Assert.Equal(HttpStatusCode.OK, templates.StatusCode);
        }

        using var create = await read.PostAsJsonAsync(
            "/api/workflow-builder/drafts",
            new { template = "text-generation" });
        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);

        using var import = await read.PostAsJsonAsync(
            "/api/workflow-builder/import",
            new { fileName = "package.zip", contentBase64 = "not-a-zip" });
        Assert.Equal(HttpStatusCode.Forbidden, import.StatusCode);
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

    private static async Task<WebServerHandle> StartLocalAsync(string data) =>
        await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data, "no-ui"),
        });

    private static async Task SetupOwnerAsync(string data)
    {
        await using var local = await StartLocalAsync(data);
        using var client = local.CreateClient();
        using var response = await client.PostAsJsonAsync(
            "/api/auth/setup",
            new
            {
                token = local.SetupToken,
                name = "owner",
                password = "correct horse battery",
            });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static HttpClient Client(WebServerHandle server)
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
            AllowAutoRedirect = true,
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

    private static async Task<(HttpResponseMessage Response, string Csrf)> LoginAsync(
        HttpClient client)
    {
        var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { name = "owner", password = "correct horse battery" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookie = response.Headers
            .GetValues("Set-Cookie")
            .SelectMany(value => value.Split(','))
            .First(value => value.TrimStart().StartsWith(
                $"{SecurityService.CsrfCookie}=",
                StringComparison.Ordinal));
        var pair = cookie.TrimStart().Split(';')[0];
        return (response, pair[(pair.IndexOf('=') + 1)..]);
    }

    private static async Task<string> CreateTokenAsync(
        HttpClient owner,
        string csrf,
        string[] scopes)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/tokens")
        {
            Content = JsonContent.Create(new { name = "builder-test", scopes }),
        };
        request.Headers.Add("X-CSRF-Token", csrf);
        using var response = await owner.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("token").GetString()!;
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
            directory?.FullName
                ?? throw new InvalidOperationException("Repository root was not found."),
            relative);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-builder-rbac-" + Guid.NewGuid().ToString("N"));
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
