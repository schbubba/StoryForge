using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.Core.Organizations;
using StoryForge.Reporting;

namespace StoryForge.Tests;

/// <summary>R6 HTTP boundary tests for reporting definition, template and branding routes.</summary>
public sealed class ReportingPublicationApiTests
{
    [Fact]
    public async Task Reporting_publication_routes_create_update_publish_archive_and_authorize()
    {
        var data = TemporaryDirectory();
        try
        {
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
            var organizationId = OrganizationIds.LocalOrganization;
            var basePath = $"/api/organizations/{organizationId}/reporting";

            using (var catalogResponse = await owner.GetAsync($"{basePath}/catalog"))
            {
                Assert.Equal(HttpStatusCode.OK, catalogResponse.StatusCode);
                using var json = JsonDocument.Parse(await catalogResponse.Content.ReadAsStringAsync());
                Assert.Equal(
                    ["docx", "pdf", "xlsx"],
                    json.RootElement.GetProperty("formats")
                        .EnumerateArray()
                        .Select(item => item.GetString()!)
                        .ToArray());
                var catalog = json.RootElement.GetProperty("catalog");
                Assert.Contains(
                    "table",
                    catalog.GetProperty("supportedBlocks")
                        .EnumerateArray()
                        .Select(item => item.GetString()!));
                Assert.True(catalog.GetProperty("limits").GetProperty("maxRowsPerTable").GetInt32() > 0);
                var datasetIds = catalog.GetProperty("datasets")
                    .EnumerateArray()
                    .Select(item => item.GetProperty("id").GetString()!)
                    .ToArray();
                Assert.NotEmpty(datasetIds);
                Assert.All(datasetIds, id =>
                    Assert.True(id.StartsWith("operations.", StringComparison.Ordinal), id));
            }

            using (var defaultBranding = await owner.GetAsync($"{basePath}/branding"))
            {
                Assert.Equal(HttpStatusCode.OK, defaultBranding.StatusCode);
                using var json = JsonDocument.Parse(await defaultBranding.Content.ReadAsStringAsync());
                Assert.Equal(
                    ReportingSchemaVersions.Branding,
                    json.RootElement.GetProperty("branding").GetProperty("schemaVersion").GetString());
            }

            var branding = ReportBrandingDefaults.Create(organizationId) with
            {
                Logo = new ReportBrandingLogo("logo-1", "image/png", 2048, "Company logo"),
            };
            using (var putBranding = await SendAsync(
                owner,
                HttpMethod.Put,
                $"{basePath}/branding",
                branding,
                csrf))
            {
                Assert.Equal(HttpStatusCode.OK, putBranding.StatusCode);
                using var json = JsonDocument.Parse(await putBranding.Content.ReadAsStringAsync());
                Assert.Equal(
                    "logo-1",
                    json.RootElement.GetProperty("branding").GetProperty("logo").GetProperty("assetId").GetString());
            }

            using (var createTemplate = await SendAsync(
                owner,
                HttpMethod.Post,
                $"{basePath}/templates",
                Template(organizationId) with { Version = 0, LogoAssetId = "logo-1" },
                csrf))
            {
                var createTemplateBody = await createTemplate.Content.ReadAsStringAsync();
                Assert.True(
                    createTemplate.StatusCode == HttpStatusCode.Created,
                    createTemplateBody);
                using var json = JsonDocument.Parse(createTemplateBody);
                var template = json.RootElement.GetProperty("template");
                Assert.Equal(1, template.GetProperty("version").GetInt32());
                Assert.Equal("draft", template.GetProperty("status").GetString());
            }

            using (var updateTemplate = await SendAsync(
                owner,
                HttpMethod.Put,
                $"{basePath}/templates/default-project/versions/1",
                Template(organizationId) with { Version = 1, FooterText = "Updated footer" },
                csrf))
            {
                Assert.Equal(HttpStatusCode.OK, updateTemplate.StatusCode);
                using var json = JsonDocument.Parse(await updateTemplate.Content.ReadAsStringAsync());
                Assert.Equal(
                    "Updated footer",
                    json.RootElement.GetProperty("template").GetProperty("footerText").GetString());
            }

            using (var publishTemplate = await SendAsync(
                owner,
                HttpMethod.Post,
                $"{basePath}/templates/default-project/versions/1/publish",
                null,
                csrf))
            {
                Assert.Equal(HttpStatusCode.OK, publishTemplate.StatusCode);
                using var json = JsonDocument.Parse(await publishTemplate.Content.ReadAsStringAsync());
                Assert.Equal("published", json.RootElement.GetProperty("template").GetProperty("status").GetString());
            }

            using (var publishTemplateAgain = await SendAsync(
                owner,
                HttpMethod.Post,
                $"{basePath}/templates/default-project/versions/1/publish",
                null,
                csrf))
            {
                Assert.Equal(HttpStatusCode.OK, publishTemplateAgain.StatusCode);
            }

            using (var rejectPublishedUpdate = await SendAsync(
                owner,
                HttpMethod.Put,
                $"{basePath}/templates/default-project/versions/1",
                Template(organizationId) with { Version = 1, FooterText = "Cannot change" },
                csrf))
            {
                Assert.Equal(HttpStatusCode.Conflict, rejectPublishedUpdate.StatusCode);
                Assert.Contains(
                    "report.version.immutable",
                    await rejectPublishedUpdate.Content.ReadAsStringAsync(),
                    StringComparison.Ordinal);
            }

            using (var createTemplateV2 = await SendAsync(
                owner,
                HttpMethod.Post,
                $"{basePath}/templates/default-project/versions",
                Template(organizationId) with { Version = 0, FooterText = "Version two" },
                csrf))
            {
                var body = await createTemplateV2.Content.ReadAsStringAsync();
                Assert.True(createTemplateV2.StatusCode == HttpStatusCode.Created, body);
                using var json = JsonDocument.Parse(body);
                Assert.Equal(2, json.RootElement.GetProperty("template").GetProperty("version").GetInt32());
            }

            using (var updateTemplateV2 = await SendAsync(
                owner,
                HttpMethod.Put,
                $"{basePath}/templates/default-project/versions/2",
                Template(organizationId) with { Version = 2, FooterText = "Version two updated" },
                csrf))
            {
                Assert.Equal(HttpStatusCode.OK, updateTemplateV2.StatusCode);
            }

            using (var publishTemplateV2 = await SendAsync(
                owner,
                HttpMethod.Post,
                $"{basePath}/templates/default-project/versions/2/publish",
                null,
                csrf))
            {
                Assert.Equal(HttpStatusCode.OK, publishTemplateV2.StatusCode);
                using var json = JsonDocument.Parse(await publishTemplateV2.Content.ReadAsStringAsync());
                Assert.Equal("published", json.RootElement.GetProperty("template").GetProperty("status").GetString());
            }

            using (var pinnedV1 = await owner.GetAsync(
                $"{basePath}/templates/default-project/versions/1"))
            {
                Assert.Equal(HttpStatusCode.OK, pinnedV1.StatusCode);
                using var json = JsonDocument.Parse(await pinnedV1.Content.ReadAsStringAsync());
                Assert.Equal("Updated footer", json.RootElement.GetProperty("template").GetProperty("footerText").GetString());
            }

            using (var publishedV2 = await owner.GetAsync(
                $"{basePath}/templates/default-project/versions/2"))
            {
                Assert.Equal(HttpStatusCode.OK, publishedV2.StatusCode);
                using var json = JsonDocument.Parse(await publishedV2.Content.ReadAsStringAsync());
                Assert.Equal("Version two updated", json.RootElement.GetProperty("template").GetProperty("footerText").GetString());
            }

            string projectId;
            using (var createProject = await SendAsync(
                owner,
                HttpMethod.Post,
                "/api/projects",
                new { name = "Reporting project" },
                csrf))
            {
                var body = await createProject.Content.ReadAsStringAsync();
                Assert.True(createProject.StatusCode == HttpStatusCode.Created, body);
                using var json = JsonDocument.Parse(body);
                projectId = json.RootElement.GetProperty("projectId").GetString()!;
            }

            using (var projectCatalogResponse = await owner.GetAsync(
                $"/api/projects/{projectId}/reporting/catalog"))
            {
                Assert.Equal(HttpStatusCode.OK, projectCatalogResponse.StatusCode);
                using var json = JsonDocument.Parse(await projectCatalogResponse.Content.ReadAsStringAsync());
                var datasetIds = json.RootElement.GetProperty("catalog").GetProperty("datasets")
                    .EnumerateArray()
                    .Select(item => item.GetProperty("id").GetString()!)
                    .ToArray();
                Assert.Contains("project.metadata", datasetIds);
                Assert.Contains("operations.work_items", datasetIds);
                Assert.DoesNotContain(datasetIds, id => id.StartsWith("project.", StringComparison.Ordinal) is false
                    && id.StartsWith("operations.", StringComparison.Ordinal) is false);
            }

            using (var missingProjectCatalog = await owner.GetAsync(
                "/api/projects/project_missing/reporting/catalog"))
            {
                Assert.Equal(HttpStatusCode.NotFound, missingProjectCatalog.StatusCode);
            }

            using (var putOverrideRequest = await SendAsync(
                owner,
                HttpMethod.Put,
                $"{basePath}/projects/{projectId}/template",
                new { templateKey = "default-project", templateVersion = 1 },
                csrf))
            {
                Assert.Equal(HttpStatusCode.OK, putOverrideRequest.StatusCode);
                using var json = JsonDocument.Parse(await putOverrideRequest.Content.ReadAsStringAsync());
                Assert.Equal(1, json.RootElement.GetProperty("templateVersion").GetInt32());
            }

            using (var getOverride = await owner.GetAsync(
                $"{basePath}/projects/{projectId}/template"))
            {
                Assert.Equal(HttpStatusCode.OK, getOverride.StatusCode);
                using var json = JsonDocument.Parse(await getOverride.Content.ReadAsStringAsync());
                Assert.Equal(
                    "default-project",
                    json.RootElement.GetProperty("templateKey").GetString());
            }

            using (var createDefinition = await SendAsync(
                owner,
                HttpMethod.Post,
                $"{basePath}/definitions",
                Definition(organizationId) with { Version = 0 },
                csrf))
            {
                Assert.Equal(HttpStatusCode.Created, createDefinition.StatusCode);
                using var json = JsonDocument.Parse(await createDefinition.Content.ReadAsStringAsync());
                Assert.Equal(1, json.RootElement.GetProperty("definition").GetProperty("version").GetInt32());
            }

            using (var updateDefinition = await SendAsync(
                owner,
                HttpMethod.Put,
                $"{basePath}/definitions/client-status-report/versions/1",
                Definition(organizationId) with { Version = 1, Title = "Updated client report" },
                csrf))
            {
                Assert.Equal(HttpStatusCode.OK, updateDefinition.StatusCode);
                using var json = JsonDocument.Parse(await updateDefinition.Content.ReadAsStringAsync());
                Assert.Equal(
                    "Updated client report",
                    json.RootElement.GetProperty("definition").GetProperty("title").GetString());
            }

            using (var publishDefinition = await SendAsync(
                owner,
                HttpMethod.Post,
                $"{basePath}/definitions/client-status-report/versions/1/publish",
                null,
                csrf))
            {
                Assert.Equal(HttpStatusCode.OK, publishDefinition.StatusCode);
                using var json = JsonDocument.Parse(await publishDefinition.Content.ReadAsStringAsync());
                Assert.Equal(
                    "published",
                    json.RootElement.GetProperty("definition").GetProperty("status").GetString());
            }

            using (var detail = await owner.GetAsync(
                $"{basePath}/definitions/client-status-report/versions/1"))
            {
                Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
                using var json = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
                var definition = json.RootElement.GetProperty("definition");
                Assert.Equal("client-status-report", definition.GetProperty("reportKey").GetString());
                Assert.Equal("Updated client report", definition.GetProperty("title").GetString());
            }

            using (var list = await owner.GetAsync(
                $"{basePath}/definitions?reportKey=client-status-report"))
            {
                Assert.Equal(HttpStatusCode.OK, list.StatusCode);
                using var json = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
                Assert.Single(json.RootElement.EnumerateArray());
                Assert.Equal(
                    "client-status-report",
                    json.RootElement[0].GetProperty("definition").GetProperty("reportKey").GetString());
            }

            using (var invalidTemplate = await SendAsync(
                owner,
                HttpMethod.Post,
                $"{basePath}/templates",
                Template(organizationId) with
                {
                    Version = 3,
                    HeaderText = "<script>alert('secret-value')</script>",
                },
                csrf))
            {
                Assert.Equal(HttpStatusCode.BadRequest, invalidTemplate.StatusCode);
                var text = await invalidTemplate.Content.ReadAsStringAsync();
                Assert.Contains("report.template.unsafe-field", text, StringComparison.Ordinal);
                Assert.DoesNotContain("secret-value", text, StringComparison.Ordinal);
                Assert.DoesNotContain("<script>", text, StringComparison.Ordinal);
            }

            using (var invalidDefinition = await SendAsync(
                owner,
                HttpMethod.Post,
                $"{basePath}/definitions/client-status-report/versions",
                Definition(organizationId) with
                {
                    Version = 2,
                    Bindings =
                    [
                        new ReportBinding(
                            "workItems",
                            "operations.unknown",
                            new Dictionary<string, string?>()),
                    ],
                    Sections =
                    [
                        new ReportSectionDefinition(
                            ReportBlockKinds.Table,
                            BindingId: "workItems",
                            Columns: ["status"]),
                    ],
                },
                csrf))
            {
                Assert.Equal(HttpStatusCode.BadRequest, invalidDefinition.StatusCode);
                var text = await invalidDefinition.Content.ReadAsStringAsync();
                Assert.Contains("report.binding.not_found", text, StringComparison.Ordinal);
            }

            using (var archive = await SendAsync(
                owner,
                HttpMethod.Post,
                $"{basePath}/definitions/client-status-report/versions/1/archive",
                null,
                csrf))
            {
                Assert.Equal(HttpStatusCode.OK, archive.StatusCode);
                using var json = JsonDocument.Parse(await archive.Content.ReadAsStringAsync());
                Assert.Equal(
                    "archived",
                    json.RootElement.GetProperty("definition").GetProperty("status").GetString());
            }

            using (var republishArchived = await SendAsync(
                owner,
                HttpMethod.Post,
                $"{basePath}/definitions/client-status-report/versions/1/publish",
                null,
                csrf))
            {
                Assert.Equal(HttpStatusCode.Conflict, republishArchived.StatusCode);
                var text = await republishArchived.Content.ReadAsStringAsync();
                Assert.Contains("report.version.immutable", text, StringComparison.Ordinal);
            }

            using (var archiveTemplate = await SendAsync(
                owner,
                HttpMethod.Post,
                $"{basePath}/templates/default-project/versions/2/archive",
                null,
                csrf))
            {
                Assert.Equal(HttpStatusCode.OK, archiveTemplate.StatusCode);
                using var json = JsonDocument.Parse(await archiveTemplate.Content.ReadAsStringAsync());
                Assert.Equal("archived", json.RootElement.GetProperty("template").GetProperty("status").GetString());
            }

            using (var republishArchivedTemplate = await SendAsync(
                owner,
                HttpMethod.Post,
                $"{basePath}/templates/default-project/versions/2/publish",
                null,
                csrf))
            {
                Assert.Equal(HttpStatusCode.Conflict, republishArchivedTemplate.StatusCode);
                Assert.Contains(
                    "report.version.immutable",
                    await republishArchivedTemplate.Content.ReadAsStringAsync(),
                    StringComparison.Ordinal);
            }

            using (var foreign = await owner.GetAsync(
                $"/api/organizations/org_other/reporting/definitions"))
            {
                Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
            }
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Reporting_publication_routes_deny_viewer_mutations_in_network_mode()
    {
        var data = TemporaryDirectory();
        try
        {
            var localOptions = new WebCommandOptions
            {
                Host = "127.0.0.1",
                Port = 0,
                DataDirectory = data,
                WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
                UiDirectory = Path.Combine(data, "no-ui"),
            };
            await using (var local = await new WebCommand().StartAsync(localOptions))
            {
                using var localOwner = Client(local, network: false);
                using var setup = await localOwner.PostAsJsonAsync(
                    "/api/auth/setup",
                    new
                    {
                        token = local.SetupToken,
                        name = "owner",
                        password = "correct horse battery",
                    });
                Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
            }

            await using var server = await new WebCommand().StartAsync(new WebCommandOptions
            {
                Host = "127.0.0.1",
                Port = 0,
                Mode = SecurityMode.Network,
                CreateCertificate = true,
                DataDirectory = data,
                WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
                UiDirectory = Path.Combine(data, "no-ui"),
            });
            using var owner = Client(server, network: true);
            var csrf = await LoginAsync(owner, "owner", "correct horse battery");
            var organizationId = OrganizationIds.LocalOrganization;
            var basePath = $"/api/organizations/{organizationId}/reporting";
            using (var createViewer = new HttpRequestMessage(
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/users")
            {
                Content = JsonContent.Create(new
                {
                    displayName = "reporting viewer",
                    loginName = "reportviewer1",
                    password = "report-viewer-pass-12345",
                    roles = new[] { RbacRoles.Viewer },
                }),
            })
            {
                createViewer.Headers.Add("X-CSRF-Token", csrf);
                using var created = await owner.SendAsync(createViewer);
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            }

            using var viewer = Client(server, network: true);
            var viewerCsrf = await LoginAsync(viewer, "reportviewer1", "report-viewer-pass-12345");
            using (var viewerGet = await viewer.GetAsync($"{basePath}/templates"))
            {
                Assert.Equal(HttpStatusCode.OK, viewerGet.StatusCode);
            }

            using (var viewerPost = await SendAsync(
                viewer,
                HttpMethod.Post,
                $"{basePath}/templates",
                Template(organizationId) with { Version = 4 },
                viewerCsrf))
            {
                Assert.Equal(HttpStatusCode.Forbidden, viewerPost.StatusCode);
            }

            using (var viewerBranding = await SendAsync(
                viewer,
                HttpMethod.Put,
                $"{basePath}/branding",
                ReportBrandingDefaults.Create(organizationId),
                viewerCsrf))
            {
                Assert.Equal(HttpStatusCode.Forbidden, viewerBranding.StatusCode);
            }

            using (var viewerForeign = await viewer.GetAsync(
                "/api/organizations/org_other/reporting/branding"))
            {
                Assert.Equal(HttpStatusCode.NotFound, viewerForeign.StatusCode);
            }
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Reporting_template_with_logo_requires_validated_branding_asset()
    {
        var data = TemporaryDirectory();
        try
        {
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
            var organizationId = OrganizationIds.LocalOrganization;
            using (var missingLogo = await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/templates",
                Template(organizationId) with { Version = 0, LogoAssetId = "logo-missing" },
                csrf))
            {
                Assert.Equal(HttpStatusCode.BadRequest, missingLogo.StatusCode);
                Assert.Contains(
                    "report.template.logo-not-found",
                    await missingLogo.Content.ReadAsStringAsync(),
                    StringComparison.Ordinal);
            }

            using (var badLogo = await SendAsync(
                owner,
                HttpMethod.Put,
                $"/api/organizations/{organizationId}/reporting/branding",
                ReportBrandingDefaults.Create(organizationId) with
                {
                    Logo = new ReportBrandingLogo("logo-1", "image/svg+xml", 2048, "Bad logo"),
                },
                csrf))
            {
                Assert.Equal(HttpStatusCode.BadRequest, badLogo.StatusCode);
                Assert.Contains(
                    "report.branding.logo.invalid",
                    await badLogo.Content.ReadAsStringAsync(),
                    StringComparison.Ordinal);
            }
        }
        finally
        {
            Delete(data);
        }
    }

    private static ReportTemplate Template(string organizationId) =>
        new(
            ReportingSchemaVersions.Template,
            organizationId,
            "default-project",
            1,
            ReportDefinitionStatuses.Draft,
            "Default project template",
            new ReportPageSettings(),
            new ReportTypography(
                ["Segoe UI", "Arial", "sans-serif"],
                10,
                new Dictionary<string, string> { ["primary"] = "#112233" }),
            HeaderText: "Confidential",
            FooterText: "Generated report",
            LogoAssetId: null,
            AllowedBlocks: ReportBlockKinds.All.ToArray());

    private static ReportDefinition Definition(string organizationId) =>
        new(
            ReportingSchemaVersions.Definition,
            organizationId,
            "client-status-report",
            1,
            ReportDefinitionStatuses.Draft,
            "Client status report",
            new ReportScope(ReportScopeKinds.Project),
            [ReportFormats.Xlsx],
            [],
            [
                new ReportBinding(
                    "workItems",
                    "operations.work_items",
                    new Dictionary<string, string?>()),
            ],
            [
                new ReportSectionDefinition(ReportBlockKinds.Heading, Text: "Client status"),
                new ReportSectionDefinition(
                    ReportBlockKinds.Table,
                    Title: "Work items",
                    BindingId: "workItems",
                    Columns: ["status"]),
            ],
            new ReportTemplateReference("default-project", 1));

    private static async Task<HttpResponseMessage> SendAsync(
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

    private static HttpClient Client(WebServerHandle server, bool network = false)
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
            AllowAutoRedirect = true,
        };
        if (network)
        {
            handler.ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null
                && string.Equals(
                    TlsCertificate.Fingerprint(
                        new System.Security.Cryptography.X509Certificates.X509Certificate2(
                            certificate)),
                    server.Fingerprint,
                    StringComparison.Ordinal);
        }

        return new HttpClient(handler) { BaseAddress = server.BaseAddress };
    }

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-reporting-publication-api-{Guid.NewGuid():N}");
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
