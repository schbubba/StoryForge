using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.Core.Organizations;
using StoryForge.Reporting;

namespace StoryForge.Tests;

/// <summary>R12 preview boundary tests: bounded, redacted and non-persistent.</summary>
public sealed class ReportingPreviewApiTests
{
    [Fact]
    public async Task Reporting_preview_returns_bounded_allowed_data_without_creating_a_job()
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
            using var owner = server.CreateClient();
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
            using (var projectResponse = await SendAsync(
                owner,
                HttpMethod.Post,
                "/api/projects",
                new { name = "Preview project" },
                csrf))
            {
                var body = await projectResponse.Content.ReadAsStringAsync();
                Assert.True(projectResponse.StatusCode == HttpStatusCode.Created, body);
            }

            string projectId;
            var list = await owner.GetStringAsync("/api/projects");
            using (var json = JsonDocument.Parse(list))
            {
                projectId = json.RootElement
                    .EnumerateArray()
                    .Single(item => item.GetProperty("name").GetString() == "Preview project")
                    .GetProperty("projectId")
                    .GetString()!;
            }

            using (var template = await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/templates",
                Template(organizationId),
                csrf))
            {
                Assert.Equal(HttpStatusCode.Created, template.StatusCode);
            }

            using (var publishTemplate = await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/templates/default-project/versions/1/publish",
                null,
                csrf))
            {
                Assert.Equal(HttpStatusCode.OK, publishTemplate.StatusCode);
            }

            using (var definition = await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/definitions",
                Definition(organizationId),
                csrf))
            {
                Assert.Equal(HttpStatusCode.Created, definition.StatusCode);
            }

            using (var publishDefinition = await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/definitions/preview-report/versions/1/publish",
                null,
                csrf))
            {
                Assert.Equal(HttpStatusCode.OK, publishDefinition.StatusCode);
            }

            var previewRequest = new
            {
                reportKey = "preview-report",
                definitionVersion = 1,
                templateKey = "default-project",
                templateVersion = 1,
                parameters = new Dictionary<string, string?>(),
                asOf = "2026-12-25T09:00:00Z",
                timeZone = "UTC",
                locale = "en-US",
            };
            using (var preview = await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/projects/{projectId}/reporting/preview",
                previewRequest,
                csrf))
            {
                var body = await preview.Content.ReadAsStringAsync();
                Assert.True(preview.StatusCode == HttpStatusCode.OK, body);
                using var json = JsonDocument.Parse(body);
                Assert.Equal("project", json.RootElement.GetProperty("scopeKind").GetString());
                var dataset = json.RootElement.GetProperty("datasets").EnumerateArray().Single();
                Assert.Equal("project.metadata", dataset.GetProperty("providerId").GetString());
                var columns = dataset.GetProperty("columns")
                    .EnumerateArray()
                    .Select(item => item.GetProperty("name").GetString()!)
                    .ToArray();
                Assert.Equal(new[] { "name", "description" }, columns);
                var row = dataset.GetProperty("rows").EnumerateArray().Single();
                Assert.Equal("Preview project", row[0].GetString());
                Assert.Equal(25, dataset.GetProperty("previewLimit").GetInt32());
            }

            var confidentialDefinition = Definition(organizationId) with
            {
                ReportKey = "preview-confidential",
                Bindings =
                [
                    new ReportBinding(
                        "artifact",
                        "project.artifact",
                        new Dictionary<string, string?>()),
                ],
                Sections =
                [
                    new ReportSectionDefinition(ReportBlockKinds.Heading, Text: "Preview"),
                    new ReportSectionDefinition(
                        ReportBlockKinds.Table,
                        Title: "Artifact content",
                        BindingId: "artifact",
                        Columns: ["content"]),
                ],
            };
            using (var confidential = await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/definitions",
                confidentialDefinition,
                csrf))
            {
                var body = await confidential.Content.ReadAsStringAsync();
                Assert.True(confidential.StatusCode == HttpStatusCode.BadRequest, body);
                Assert.Contains("report.request.failed", body, StringComparison.Ordinal);
            }

            using (var jobs = await owner.GetAsync(
                $"/api/projects/{projectId}/reporting/generations"))
            {
                Assert.Equal(HttpStatusCode.OK, jobs.StatusCode);
                using var json = JsonDocument.Parse(await jobs.Content.ReadAsStringAsync());
                Assert.Empty(json.RootElement.EnumerateArray());
            }

            using (var mismatch = await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/preview",
                previewRequest,
                csrf))
            {
                Assert.Equal(HttpStatusCode.BadRequest, mismatch.StatusCode);
                Assert.Contains(
                    "report.scope.invalid",
                    await mismatch.Content.ReadAsStringAsync(),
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
            "preview-report",
            1,
            ReportDefinitionStatuses.Draft,
            "Preview report",
            new ReportScope(ReportScopeKinds.Project),
            [ReportFormats.Xlsx],
            [],
            [
                new ReportBinding(
                    "metadata",
                    "project.metadata",
                    new Dictionary<string, string?>()),
            ],
            [
                new ReportSectionDefinition(ReportBlockKinds.Heading, Text: "Preview"),
                new ReportSectionDefinition(
                    ReportBlockKinds.Table,
                    Title: "Project metadata",
                    BindingId: "metadata",
                    Columns: ["name", "description"]),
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

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-reporting-preview-api-{Guid.NewGuid():N}");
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
