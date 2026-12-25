using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Organizations;

namespace StoryForge.Tests;

/// <summary>
/// The organization document routes have their own organization-scoped
/// authorization boundary and never serve another organization's documents.
/// </summary>
public sealed class OrganizationDocumentApiTests
{
    private static readonly DateTimeOffset CreatedAt =
        new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Organization_document_routes_enforce_owner_scope_and_reporting_read()
    {
        var data = TemporaryDirectory();
        try
        {
            var bytes = Encoding.UTF8.GetBytes("%PDF-1.4 organization document");
            var store = new WorkflowRunStore(Path.Combine(data, "runs.db"));
            store.AddOrganizationDocumentVersion(
                OrganizationIds.LocalOrganization,
                "q4-report",
                "gen_local",
                "report",
                "application/pdf",
                "Q4 report.pdf",
                bytes,
                CreatedAt);
            store.AddOrganizationDocumentVersion(
                OrganizationIds.LocalOrganization,
                "q4-report",
                "gen_local_2",
                "report",
                "application/pdf",
                "Q4 report.pdf",
                Encoding.UTF8.GetBytes("%PDF-1.4 organization document v2"),
                CreatedAt.AddMinutes(1));
            store.AddOrganizationDocumentVersion(
                "org_other",
                "other-report",
                "gen_other",
                "report",
                "application/pdf",
                "Other report.pdf",
                Encoding.UTF8.GetBytes("other organization document"),
                CreatedAt);

            SqliteConnection.ClearAllPools();
            await using var server = await new WebCommand().StartAsync(new WebCommandOptions
            {
                Host = "127.0.0.1",
                Port = 0,
                DataDirectory = data,
                WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
                UiDirectory = Path.Combine(data, "no-ui"),
            });
            using var owner = Client(server);
            using (var setup = await owner.PostAsJsonAsync(
                "/api/auth/setup",
                new
                {
                    token = server.SetupToken,
                    name = "owner",
                    password = "correct horse battery",
                }))
            {
                Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
            }

            var csrf = await LoginAsync(owner, "owner", "correct horse battery");

            using (var list = await owner.GetAsync(
                $"/api/organizations/{OrganizationIds.LocalOrganization}/documents"))
            {
                Assert.Equal(HttpStatusCode.OK, list.StatusCode);
                using var json = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
                Assert.Equal(1, json.RootElement.GetProperty("total").GetInt32());
                var family = Assert.Single(
                    json.RootElement.GetProperty("families").EnumerateArray(),
                    item => item.GetProperty("artifactId").GetString() == "q4-report");
                Assert.Equal(2, family.GetProperty("versions").GetArrayLength());
                Assert.DoesNotContain(
                    "other-report",
                    json.RootElement.GetRawText(),
                    StringComparison.Ordinal);
            }

            using (var detail = await owner.GetAsync(
                $"/api/organizations/{OrganizationIds.LocalOrganization}"
                + "/documents/q4-report/versions/1"))
            {
                Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
                var text = await detail.Content.ReadAsStringAsync();
                Assert.Contains("/documents/q4-report/versions/1/content", text);
                Assert.DoesNotContain(data, text, StringComparison.OrdinalIgnoreCase);
            }

            using (var content = await owner.GetAsync(
                $"/api/organizations/{OrganizationIds.LocalOrganization}"
                + "/documents/q4-report/versions/1/content"))
            {
                Assert.Equal(HttpStatusCode.OK, content.StatusCode);
                Assert.Equal("application/pdf", content.Content.Headers.ContentType?.MediaType);
                Assert.Equal(bytes, await content.Content.ReadAsByteArrayAsync());
            }

            using (var foreignList = await owner.GetAsync(
                "/api/organizations/org_other/documents"))
            {
                Assert.Equal(HttpStatusCode.NotFound, foreignList.StatusCode);
            }

            using (var foreignDetail = await owner.GetAsync(
                "/api/organizations/org_other/documents/other-report/versions/1"))
            {
                Assert.Equal(HttpStatusCode.NotFound, foreignDetail.StatusCode);
            }

            using (var foreignContent = await owner.GetAsync(
                "/api/organizations/org_other/documents/other-report/versions/1/content"))
            {
                Assert.Equal(HttpStatusCode.NotFound, foreignContent.StatusCode);
            }

            // A second human with only reporting.read through the viewer role can
            // read the organization document library.
            using (var create = new HttpRequestMessage(
                HttpMethod.Post,
                $"/api/organizations/{OrganizationIds.LocalOrganization}/users")
            {
                Content = JsonContent.Create(new
                {
                    displayName = "doc viewer",
                    loginName = "docviewer1",
                    password = "docviewer-pass-12345",
                    roles = new[] { RbacRoles.Viewer },
                }),
            })
            {
                create.Headers.Add("X-CSRF-Token", csrf);
                using var created = await owner.SendAsync(create);
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            }

            using var viewer = Client(server);
            await LoginAsync(viewer, "docviewer1", "docviewer-pass-12345");
            using (var viewerList = await viewer.GetAsync(
                $"/api/organizations/{OrganizationIds.LocalOrganization}/documents"))
            {
                Assert.Equal(HttpStatusCode.OK, viewerList.StatusCode);
            }
            using (var viewerForeign = await viewer.GetAsync(
                "/api/organizations/org_other/documents"))
            {
                Assert.Equal(HttpStatusCode.NotFound, viewerForeign.StatusCode);
            }
        }
        finally
        {
            Delete(data);
        }
    }

    private static async Task<string> LoginAsync(
        HttpClient client,
        string name,
        string password)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { name, password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookies = response.Headers
            .GetValues("Set-Cookie")
            .SelectMany(value => value.Split(','))
            .Select(value => value.TrimStart())
            .ToArray();
        var csrf = cookies
            .First(value => value.StartsWith(
                $"{SecurityService.CsrfCookie}=",
                StringComparison.Ordinal));
        var csrfPair = csrf.Split(';')[0];
        return csrfPair[(csrfPair.IndexOf('=') + 1)..];
    }

    private static HttpClient Client(WebServerHandle server)
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
            AllowAutoRedirect = true,
        };
        return new HttpClient(handler) { BaseAddress = server.BaseAddress };
    }

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-org-document-api-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(path, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
