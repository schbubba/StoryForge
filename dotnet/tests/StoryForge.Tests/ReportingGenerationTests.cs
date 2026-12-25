using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.App.Web.Artifacts;
using StoryForge.App.Web.Reporting;
using StoryForge.App.Web.Workflows;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Artifacts;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;
using StoryForge.Core.Workflows;
using StoryForge.Operations;
using StoryForge.Reporting;
using StoryForge.Reporting.Audit;

namespace StoryForge.Tests;

/// <summary>R11 HTTP, worker, idempotency, lineage and recovery tests.</summary>
public sealed class ReportingGenerationTests
{
    private static readonly DateTimeOffset AsOf =
        new(2026, 12, 25, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Reporting_generation_runs_end_to_end_with_idempotency_lineage_and_audit()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartLocalAsync(data);
            using var client = server.CreateClient();
            var projectId = await CreateProjectAsync(client, "Reporting project");
            var organizationId = OrganizationIds.LocalOrganization;
            var template = Template(organizationId);
            using (var created = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/templates",
                template with { Version = 0 }))
            {
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            }

            using (var published = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/templates/default-project/versions/1/publish",
                null))
            {
                Assert.Equal(HttpStatusCode.OK, published.StatusCode);
            }

            using (var created = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/definitions",
                ProjectDefinition(organizationId, "project-status") with { Version = 0 }))
            {
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            }

            using (var published = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/definitions/project-status/versions/1/publish",
                null))
            {
                Assert.Equal(HttpStatusCode.OK, published.StatusCode);
            }

            using (var created = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/definitions",
                OrganizationDefinition(organizationId) with { Version = 0 }))
            {
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            }

            using (var published = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/definitions/operations-status/versions/1/publish",
                null))
            {
                Assert.Equal(HttpStatusCode.OK, published.StatusCode);
            }

            var request = new
            {
                reportKey = "project-status",
                definitionVersion = 1,
                templateKey = "default-project",
                templateVersion = 1,
                format = "xlsx",
                parameters = new Dictionary<string, string?>(),
                asOf = AsOf,
                timeZone = "UTC",
                locale = "en-US",
            };
            string generationId;
            using (var first = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/projects/{projectId}/reporting/generations",
                request,
                idempotencyKey: "gen-key-1"))
            {
                var body = await first.Content.ReadAsStringAsync();
                Assert.True(first.StatusCode == HttpStatusCode.Accepted, body);
                using var json = JsonDocument.Parse(body);
                generationId = json.RootElement.GetProperty("generationId").GetString()!;
                Assert.Equal("queued", json.RootElement.GetProperty("state").GetString());
                Assert.Equal("generate", json.RootElement.GetProperty("requestKind").GetString());
                Assert.DoesNotContain("parameters", body, StringComparison.OrdinalIgnoreCase);
            }

            using (var duplicate = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/projects/{projectId}/reporting/generations",
                request,
                idempotencyKey: "gen-key-1"))
            {
                Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode);
                using var json = JsonDocument.Parse(await duplicate.Content.ReadAsStringAsync());
                Assert.Equal(generationId, json.RootElement.GetProperty("generationId").GetString());
            }

            using (var conflict = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/projects/{projectId}/reporting/generations",
                new
                {
                    reportKey = "project-status",
                    definitionVersion = 1,
                    templateKey = "default-project",
                    templateVersion = 1,
                    format = "docx",
                    parameters = new Dictionary<string, string?>(),
                    asOf = AsOf,
                    timeZone = "UTC",
                    locale = "en-US",
                },
                idempotencyKey: "gen-key-1"))
            {
                Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
                Assert.Contains(
                    "report.idempotency.conflict",
                    await conflict.Content.ReadAsStringAsync(),
                    StringComparison.Ordinal);
            }

            var completed = await WaitForStateAsync(
                client,
                $"/api/projects/{projectId}/reporting/generations/{generationId}",
                "completed");
            var outputVersion = completed.GetProperty("outputArtifactVersion").GetInt32();
            var outputArtifactId = completed.GetProperty("outputArtifactId").GetString();
            var outputSha = completed.GetProperty("outputSha256").GetString();
            Assert.Equal("report:project-status:xlsx", outputArtifactId);
            Assert.Equal(1, outputVersion);
            Assert.False(string.IsNullOrWhiteSpace(outputSha));
            Assert.Equal(1, completed.GetProperty("attempts").GetInt32());
            Assert.Equal(
                $"/api/projects/{projectId}/reporting/generations/{generationId}/download",
                completed.GetProperty("outputContentUrl").GetString());
            var sources = completed.GetProperty("sources");
            Assert.Contains(
                sources.EnumerateArray(),
                source => source.GetProperty("sourceType").GetString() == "project"
                    && source.GetProperty("sourceId").GetString() == projectId
                    && source.GetProperty("bindingId").GetString() == "projectInfo");

            using (var download = await client.GetAsync(
                $"/api/projects/{projectId}/reporting/generations/{generationId}/download"))
            {
                Assert.Equal(HttpStatusCode.OK, download.StatusCode);
                var bytes = await download.Content.ReadAsByteArrayAsync();
                Assert.True(bytes.Length > 100);
                Assert.Equal("PK", System.Text.Encoding.ASCII.GetString(bytes, 0, 2));
                using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
                Assert.Contains(archive.Entries, entry => entry.FullName == "xl/workbook.xml");
            }

            using (var projects = await client.GetAsync("/api/projects"))
            {
                Assert.Equal(HttpStatusCode.OK, projects.StatusCode);
                using var json = JsonDocument.Parse(await projects.Content.ReadAsStringAsync());
                var listed = Assert.Single(
                    json.RootElement.EnumerateArray(),
                    item => item.GetProperty("projectId").GetString() == projectId);
                Assert.Equal(0, listed.GetProperty("runCount").GetInt32());
            }

            using (var artifacts = await client.GetAsync($"/api/projects/{projectId}/artifacts"))
            {
                Assert.Equal(HttpStatusCode.OK, artifacts.StatusCode);
                using var json = JsonDocument.Parse(await artifacts.Content.ReadAsStringAsync());
                var family = Assert.Single(
                    json.RootElement.GetProperty("families").EnumerateArray(),
                    item => item.GetProperty("artifactId").GetString() == outputArtifactId);
                Assert.Single(family.GetProperty("versions").EnumerateArray());
            }

            string regeneratedId;
            using (var regenerate = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/projects/{projectId}/reporting/generations/{generationId}/regenerate",
                null,
                idempotencyKey: "regen-key-1"))
            {
                Assert.Equal(HttpStatusCode.Accepted, regenerate.StatusCode);
                using var json = JsonDocument.Parse(await regenerate.Content.ReadAsStringAsync());
                regeneratedId = json.RootElement.GetProperty("generationId").GetString()!;
                Assert.Equal("regenerate", json.RootElement.GetProperty("requestKind").GetString());
                Assert.Equal(generationId, json.RootElement.GetProperty("previousGenerationId").GetString());
            }

            var regenerated = await WaitForStateAsync(
                client,
                $"/api/projects/{projectId}/reporting/generations/{regeneratedId}",
                "completed");
            Assert.Equal(outputArtifactId, regenerated.GetProperty("outputArtifactId").GetString());
            Assert.Equal(outputVersion, regenerated.GetProperty("outputArtifactVersion").GetInt32());
            Assert.Equal(outputSha, regenerated.GetProperty("outputSha256").GetString());

            string refreshedId;
            using (var refresh = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/projects/{projectId}/reporting/generations/{generationId}/refresh",
                new { asOf = AsOf.AddDays(1) },
                idempotencyKey: "refresh-key-1"))
            {
                Assert.Equal(HttpStatusCode.Accepted, refresh.StatusCode);
                using var json = JsonDocument.Parse(await refresh.Content.ReadAsStringAsync());
                refreshedId = json.RootElement.GetProperty("generationId").GetString()!;
                Assert.Equal("refresh", json.RootElement.GetProperty("requestKind").GetString());
            }

            var refreshed = await WaitForStateAsync(
                client,
                $"/api/projects/{projectId}/reporting/generations/{refreshedId}",
                "completed");
            Assert.Equal(outputArtifactId, refreshed.GetProperty("outputArtifactId").GetString());
            Assert.Equal(2, refreshed.GetProperty("outputArtifactVersion").GetInt32());
            Assert.NotEqual(outputSha, refreshed.GetProperty("outputSha256").GetString());

            using (var artifacts = await client.GetAsync($"/api/projects/{projectId}/artifacts"))
            {
                using var json = JsonDocument.Parse(await artifacts.Content.ReadAsStringAsync());
                var family = Assert.Single(
                    json.RootElement.GetProperty("families").EnumerateArray(),
                    item => item.GetProperty("artifactId").GetString() == outputArtifactId);
                Assert.Equal(2, family.GetProperty("versions").GetArrayLength());
            }

            using (var oldDownload = await client.GetAsync(
                $"/api/projects/{projectId}/reporting/generations/{generationId}/download"))
            {
                Assert.Equal(HttpStatusCode.OK, oldDownload.StatusCode);
                var oldSha = Convert.ToHexString(
                        System.Security.Cryptography.SHA256.HashData(
                            await oldDownload.Content.ReadAsByteArrayAsync()))
                    .ToLowerInvariant();
                Assert.Equal(outputSha, oldSha);
            }

            string organizationGenerationId;
            using (var orgCreate = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/generations",
                new
                {
                    reportKey = "operations-status",
                    definitionVersion = 1,
                    templateKey = "default-project",
                    templateVersion = 1,
                    format = "docx",
                    parameters = new Dictionary<string, string?>(),
                    asOf = AsOf,
                    timeZone = "UTC",
                    locale = "en-US",
                },
                idempotencyKey: "org-gen-key-1"))
            {
                var body = await orgCreate.Content.ReadAsStringAsync();
                Assert.True(orgCreate.StatusCode == HttpStatusCode.Accepted, body);
                using var json = JsonDocument.Parse(body);
                organizationGenerationId = json.RootElement.GetProperty("generationId").GetString()!;
            }

            var orgCompleted = await WaitForStateAsync(
                client,
                $"/api/organizations/{organizationId}/reporting/generations/{organizationGenerationId}",
                "completed");
            var orgContentUrl = orgCompleted.GetProperty("outputContentUrl").GetString();
            Assert.False(string.IsNullOrWhiteSpace(orgContentUrl));
            using (var orgDownload = await client.GetAsync(orgContentUrl))
            {
                Assert.Equal(HttpStatusCode.OK, orgDownload.StatusCode);
                var bytes = await orgDownload.Content.ReadAsByteArrayAsync();
                Assert.Equal("PK", System.Text.Encoding.ASCII.GetString(bytes, 0, 2));
                using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
                Assert.Contains(archive.Entries, entry => entry.FullName == "word/document.xml");
            }

            using (var orgProjects = await client.GetAsync(
                $"/api/projects/{projectId}/reporting/generations"))
            {
                using var json = JsonDocument.Parse(await orgProjects.Content.ReadAsStringAsync());
                Assert.DoesNotContain(
                    json.RootElement.EnumerateArray(),
                    item => item.GetProperty("generationId").GetString() == organizationGenerationId);
            }

            using (var orgList = await client.GetAsync(
                $"/api/organizations/{organizationId}/reporting/generations"))
            {
                using var json = JsonDocument.Parse(await orgList.Content.ReadAsStringAsync());
                Assert.DoesNotContain(
                    json.RootElement.EnumerateArray(),
                    item => item.GetProperty("generationId").GetString() == generationId);
                Assert.Contains(
                    json.RootElement.EnumerateArray(),
                    item => item.GetProperty("generationId").GetString() == organizationGenerationId);
            }

            using (var hidden = await client.GetAsync(
                $"/api/organizations/{organizationId}/reporting/generations/{generationId}"))
            {
                Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
            }

            using (var wrongProject = await client.GetAsync(
                $"/api/projects/project_other/reporting/generations/{generationId}"))
            {
                Assert.Equal(HttpStatusCode.NotFound, wrongProject.StatusCode);
            }

            var auditEvents = await WaitForAuditEventsAsync(
                client,
                "report.generated",
                2);
            Assert.Contains(
                auditEvents,
                item => item.GetProperty("eventType").GetString() == "report.generated"
                    && item.GetProperty("metadata").GetProperty("generationId").GetString() == generationId
                    && item.GetProperty("metadata").GetProperty("outputHash").GetString() == outputSha);
            var requested = await AuditAsync(client, "report.generation.requested");
            Assert.Contains(
                requested,
                item => item.GetProperty("metadata").GetProperty("generationId").GetString() == generationId);
            var downloaded = await AuditAsync(client, "report.document.downloaded");
            Assert.Contains(
                downloaded,
                item => item.GetProperty("metadata").GetProperty("generationId").GetString() == generationId);
            var read = await AuditAsync(client, "report.document.read");
            Assert.Contains(
                read,
                item => item.GetProperty("metadata").GetProperty("generationId").GetString() == generationId);
            foreach (var item in auditEvents)
            {
                var metadata = item.GetProperty("metadata").GetRawText();
                Assert.DoesNotContain("parameters", metadata, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Reporting project", metadata, StringComparison.Ordinal);
                Assert.DoesNotContain(data, metadata, StringComparison.Ordinal);
            }

            using (var cancelCompleted = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/projects/{projectId}/reporting/generations/{generationId}/cancel",
                null))
            {
                Assert.Equal(HttpStatusCode.OK, cancelCompleted.StatusCode);
                using var json = JsonDocument.Parse(await cancelCompleted.Content.ReadAsStringAsync());
                Assert.Equal("completed", json.RootElement.GetProperty("state").GetString());
            }
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Reporting_generation_denies_viewers_and_reports_safe_errors()
    {
        var data = TemporaryDirectory();
        try
        {
            var local = TemporaryDirectory();
            try
            {
                await using var server = await StartLocalAsync(local);
                using var client = server.CreateClient();
                var projectId = await CreateProjectAsync(client, "Safe error project");
                var organizationId = OrganizationIds.LocalOrganization;
                using (var created = await SendAsync(
                    client,
                    HttpMethod.Post,
                    $"/api/organizations/{organizationId}/reporting/templates",
                    Template(organizationId) with { Version = 0 }))
                {
                    Assert.Equal(HttpStatusCode.Created, created.StatusCode);
                }

                using (var published = await SendAsync(
                    client,
                    HttpMethod.Post,
                    $"/api/organizations/{organizationId}/reporting/templates/default-project/versions/1/publish",
                    null))
                {
                    Assert.Equal(HttpStatusCode.OK, published.StatusCode);
                }

                using (var created = await SendAsync(
                    client,
                    HttpMethod.Post,
                    $"/api/organizations/{organizationId}/reporting/definitions",
                    ProjectDefinition(organizationId, "bad-binding") with
                    {
                        Version = 0,
                        Bindings =
                        [
                            new ReportBinding(
                                "artifact",
                                "project.artifact",
                                new Dictionary<string, string?>
                                {
                                    ["artifactId"] = "missing-artifact",
                                    ["version"] = "1",
                                }),
                        ],
                        Sections =
                        [
                            new ReportSectionDefinition(ReportBlockKinds.Heading, Text: "Missing artifact"),
                            new ReportSectionDefinition(
                                ReportBlockKinds.Table,
                                Title: "Artifact",
                                BindingId: "artifact",
                                Columns: ["artifact_id", "status"]),
                        ],
                    }))
                {
                    Assert.Equal(HttpStatusCode.Created, created.StatusCode);
                }

                using (var published = await SendAsync(
                    client,
                    HttpMethod.Post,
                    $"/api/organizations/{organizationId}/reporting/definitions/bad-binding/versions/1/publish",
                    null))
                {
                    Assert.Equal(HttpStatusCode.OK, published.StatusCode);
                }

                using (var invalid = await SendAsync(
                    client,
                    HttpMethod.Post,
                    $"/api/projects/{projectId}/reporting/generations",
                    new
                    {
                        reportKey = "bad-binding",
                        definitionVersion = 1,
                        templateKey = "default-project",
                        templateVersion = 1,
                        format = "xlsx",
                        parameters = new Dictionary<string, string?>
                        {
                            ["label"] = "SENTINEL_SECRET_PARAMETER_VALUE",
                        },
                    },
                    idempotencyKey: "safe-error-key-1"))
                {
                    Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
                    var body = await invalid.Content.ReadAsStringAsync();
                    Assert.Contains("report.parameter.invalid", body, StringComparison.Ordinal);
                    Assert.DoesNotContain("SENTINEL_SECRET_PARAMETER_VALUE", body, StringComparison.Ordinal);
                }

                using (var missingKey = await SendAsync(
                    client,
                    HttpMethod.Post,
                    $"/api/projects/{projectId}/reporting/generations",
                    new
                    {
                        reportKey = "bad-binding",
                        definitionVersion = 1,
                        templateKey = "default-project",
                        templateVersion = 1,
                        format = "xlsx",
                    }))
                {
                    Assert.Equal(HttpStatusCode.BadRequest, missingKey.StatusCode);
                }

                string generationId;
                using (var accepted = await SendAsync(
                    client,
                    HttpMethod.Post,
                    $"/api/projects/{projectId}/reporting/generations",
                    new
                    {
                        reportKey = "bad-binding",
                        definitionVersion = 1,
                        templateKey = "default-project",
                        templateVersion = 1,
                        format = "xlsx",
                        parameters = new Dictionary<string, string?>(),
                        asOf = AsOf,
                        timeZone = "UTC",
                        locale = "en-US",
                    },
                    idempotencyKey: "safe-error-key-2"))
                {
                    Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
                    using var json = JsonDocument.Parse(await accepted.Content.ReadAsStringAsync());
                    generationId = json.RootElement.GetProperty("generationId").GetString()!;
                }

                var failed = await WaitForStateAsync(
                    client,
                    $"/api/projects/{projectId}/reporting/generations/{generationId}",
                    "failed");
                Assert.Equal("report.binding.not_found", failed.GetProperty("errorCode").GetString());
                Assert.Equal(JsonValueKind.Null, failed.GetProperty("outputArtifactId").ValueKind);
                var failedText = failed.GetRawText();
                Assert.DoesNotContain("missing-artifact", failedText, StringComparison.Ordinal);
                Assert.DoesNotContain(local, failedText, StringComparison.Ordinal);
                using (var artifacts = await client.GetAsync($"/api/projects/{projectId}/artifacts"))
                {
                    using var json = JsonDocument.Parse(await artifacts.Content.ReadAsStringAsync());
                    Assert.DoesNotContain(
                        json.RootElement.GetProperty("families").EnumerateArray(),
                        item => item.GetProperty("artifactId").GetString() == "report:bad-binding:xlsx");
                }

                var failedAudit = await WaitForAuditEventsAsync(
                    client,
                    "report.generation.failed",
                    1);
                Assert.Contains(
                    failedAudit,
                    item => item.GetProperty("metadata").GetProperty("generationId").GetString() == generationId
                        && item.GetProperty("metadata").GetProperty("errorCode").GetString()
                            == "report.binding.not_found");
            }
            finally
            {
                Delete(local);
            }

            var networkData = TemporaryDirectory();
            try
            {
                await using (var localSetup = await StartLocalAsync(networkData))
                {
                    await Task.CompletedTask;
                }

                await using var network = await new WebCommand().StartAsync(new WebCommandOptions
                {
                    Host = "127.0.0.1",
                    Port = 0,
                    Mode = SecurityMode.Network,
                CreateCertificate = true,
                    DataDirectory = networkData,
                    WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
                    UiDirectory = Path.Combine(networkData, "no-ui"),
                });
                using var owner = Client(network, network: true);
            var csrf = await LoginAsync(owner, "owner", "correct horse battery");
            var organizationId = OrganizationIds.LocalOrganization;
            string projectId;
            using (var createProject = await SendAsync(
                owner,
                HttpMethod.Post,
                "/api/projects",
                new { name = "Viewer denial project" },
                csrf))
            {
                Assert.Equal(HttpStatusCode.Created, createProject.StatusCode);
                using var json = JsonDocument.Parse(await createProject.Content.ReadAsStringAsync());
                projectId = json.RootElement.GetProperty("projectId").GetString()!;
            }

            using (var created = await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/templates",
                Template(organizationId) with { Version = 0 },
                csrf))
            {
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            }

            using (var published = await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/templates/default-project/versions/1/publish",
                null,
                csrf))
            {
                Assert.Equal(HttpStatusCode.OK, published.StatusCode);
            }

            using (var created = await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/definitions",
                ProjectDefinition(organizationId, "project-status") with { Version = 0 },
                csrf))
            {
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            }

            using (var published = await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/definitions/project-status/versions/1/publish",
                null,
                csrf))
            {
                Assert.Equal(HttpStatusCode.OK, published.StatusCode);
            }

            string viewerGenerationId;
            using (var accepted = await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/projects/{projectId}/reporting/generations",
                new
                {
                    reportKey = "project-status",
                    definitionVersion = 1,
                    templateKey = "default-project",
                    templateVersion = 1,
                    format = "xlsx",
                    parameters = new Dictionary<string, string?>(),
                    asOf = AsOf,
                    timeZone = "UTC",
                    locale = "en-US",
                },
                csrf,
                "viewer-generation-key"))
            {
                Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
                using var json = JsonDocument.Parse(await accepted.Content.ReadAsStringAsync());
                viewerGenerationId = json.RootElement.GetProperty("generationId").GetString()!;
            }

            await WaitForStateAsync(
                owner,
                $"/api/projects/{projectId}/reporting/generations/{viewerGenerationId}",
                "completed");

            using (var createViewer = await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/users",
                new
                {
                    displayName = "reporting viewer",
                    loginName = "reportgenviewer",
                    password = "report-viewer-pass-12345",
                    roles = new[] { RbacRoles.Viewer },
                },
                csrf))
            {
                Assert.Equal(HttpStatusCode.Created, createViewer.StatusCode);
            }

            using var viewer = Client(network, network: true);
            var viewerCsrf = await LoginAsync(viewer, "reportgenviewer", "report-viewer-pass-12345");
            using (var viewerList = await viewer.GetAsync(
                $"/api/projects/{projectId}/reporting/generations"))
            {
                Assert.Equal(HttpStatusCode.OK, viewerList.StatusCode);
            }

            using (var viewerOrgList = await viewer.GetAsync(
                $"/api/organizations/{organizationId}/reporting/generations"))
            {
                Assert.Equal(HttpStatusCode.OK, viewerOrgList.StatusCode);
            }

            using (var viewerStatus = await viewer.GetAsync(
                $"/api/projects/{projectId}/reporting/generations/{viewerGenerationId}"))
            {
                Assert.Equal(HttpStatusCode.OK, viewerStatus.StatusCode);
            }

            using (var viewerDownload = await viewer.GetAsync(
                $"/api/projects/{projectId}/reporting/generations/{viewerGenerationId}/download"))
            {
                Assert.Equal(HttpStatusCode.OK, viewerDownload.StatusCode);
            }

            using (var deniedProject = await SendAsync(
                viewer,
                HttpMethod.Post,
                $"/api/projects/{projectId}/reporting/generations",
                new
                {
                    reportKey = "project-status",
                    definitionVersion = 1,
                    templateKey = "default-project",
                    templateVersion = 1,
                    format = "xlsx",
                },
                viewerCsrf,
                "viewer-key-1"))
            {
                Assert.Equal(HttpStatusCode.Forbidden, deniedProject.StatusCode);
            }

            using (var deniedOrg = await SendAsync(
                viewer,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/generations",
                new
                {
                    reportKey = "operations-status",
                    definitionVersion = 1,
                    templateKey = "default-project",
                    templateVersion = 1,
                    format = "docx",
                },
                viewerCsrf,
                "viewer-key-2"))
            {
                Assert.Equal(HttpStatusCode.Forbidden, deniedOrg.StatusCode);
            }

                using (var foreignOrg = await viewer.GetAsync(
                    "/api/organizations/org_other/reporting/generations"))
                {
                    Assert.Equal(HttpStatusCode.NotFound, foreignOrg.StatusCode);
                }
            }
            finally
            {
                Delete(networkData);
            }
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Reporting_worker_recovers_an_expired_lease_without_partial_artifact()
    {
        var data = TemporaryDirectory();
        try
        {
            var organizationId = OrganizationIds.LocalOrganization;
            string projectId;
            await using (var server = await StartLocalAsync(data))
            {
                using var client = server.CreateClient();
                projectId = await CreateProjectAsync(client, "Recovery project");
                using (var created = await SendAsync(
                    client,
                    HttpMethod.Post,
                    $"/api/organizations/{organizationId}/reporting/templates",
                    Template(organizationId) with { Version = 0 }))
                {
                    Assert.Equal(HttpStatusCode.Created, created.StatusCode);
                }

                using (var published = await SendAsync(
                    client,
                    HttpMethod.Post,
                    $"/api/organizations/{organizationId}/reporting/templates/default-project/versions/1/publish",
                    null))
                {
                    Assert.Equal(HttpStatusCode.OK, published.StatusCode);
                }

                using (var created = await SendAsync(
                    client,
                    HttpMethod.Post,
                    $"/api/organizations/{organizationId}/reporting/definitions",
                    ProjectDefinition(organizationId, "project-status") with { Version = 0 }))
                {
                    Assert.Equal(HttpStatusCode.Created, created.StatusCode);
                }

                using (var published = await SendAsync(
                    client,
                    HttpMethod.Post,
                    $"/api/organizations/{organizationId}/reporting/definitions/project-status/versions/1/publish",
                    null))
                {
                    Assert.Equal(HttpStatusCode.OK, published.StatusCode);
                }
            }

            var store = new ReportingStore(Path.Combine(data, "reporting.db"));
            var runs = new WorkflowRunStore(Path.Combine(data, "runs.db"));
            Assert.Empty(runs.ListProjectArtifacts(projectId));
            var crashedAt = DateTimeOffset.UtcNow.AddMinutes(-1);
            var request = new ReportGenerationJobRequest(
                organizationId,
                projectId,
                "project-status",
                1,
                "default-project",
                1,
                "xlsx",
                "crash-key-1",
                "crash-fingerprint-1");
            var crashJob = store.CreateGenerationJob(
                request,
                new ReportGenerationRequestInput(
                    RbacPrincipal.UserType,
                    UserIds.LocalOwner,
                    "Local owner",
                    null,
                    new Dictionary<string, string?>(),
                    crashedAt,
                    "UTC",
                    "en-US"),
                crashedAt).Job;
            var expiredJob = store.CreateGenerationJob(
                request with
                {
                    IdempotencyKey = "expired-key-1",
                    RequestFingerprint = "expired-fingerprint-1",
                    MaxAttempts = 1,
                },
                new ReportGenerationRequestInput(
                    RbacPrincipal.UserType,
                    UserIds.LocalOwner,
                    "Local owner",
                    null,
                    new Dictionary<string, string?>(),
                    crashedAt,
                    "UTC",
                    "en-US"),
                crashedAt).Job;
            var cancelledJob = store.CreateGenerationJob(
                request with
                {
                    IdempotencyKey = "cancel-key-1",
                    RequestFingerprint = "cancel-fingerprint-1",
                },
                new ReportGenerationRequestInput(
                    RbacPrincipal.UserType,
                    UserIds.LocalOwner,
                    "Local owner",
                    null,
                    new Dictionary<string, string?>(),
                    crashedAt,
                    "UTC",
                    "en-US"),
                crashedAt).Job;
            Assert.Equal(
                ReportingGenerationJobStates.Cancelled,
                store.RequestGenerationCancellation(
                    organizationId,
                    cancelledJob.GenerationId,
                    crashedAt.AddSeconds(1))!.State);
            var deniedJob = store.CreateGenerationJob(
                request with
                {
                    IdempotencyKey = "denied-key-1",
                    RequestFingerprint = "denied-fingerprint-1",
                },
                new ReportGenerationRequestInput(
                    RbacPrincipal.UserType,
                    "user_missing",
                    "Missing user",
                    null,
                    new Dictionary<string, string?>(),
                    crashedAt,
                    "UTC",
                    "en-US"),
                crashedAt).Job;
            Assert.Equal(ReportingGenerationJobStates.Queued, deniedJob.State);

            using (var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = Path.Combine(data, "reporting.db"),
                }.ToString()))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    UPDATE report_generation_jobs
                    SET state = 'running',
                        attempts = 1,
                        lease_owner = 'crashed-worker',
                        lease_expires_at = $expired,
                        started_at = $started,
                        updated_at = $started,
                        row_version = row_version + 1
                    WHERE organization_id = $org
                      AND generation_id IN ($crash, $expiredJob);
                    """;
                command.Parameters.AddWithValue("$expired", crashedAt.AddSeconds(10).ToString("O"));
                command.Parameters.AddWithValue("$started", crashedAt.ToString("O"));
                command.Parameters.AddWithValue("$org", organizationId);
                command.Parameters.AddWithValue("$crash", crashJob.GenerationId);
                command.Parameters.AddWithValue("$expiredJob", expiredJob.GenerationId);
                Assert.Equal(2, command.ExecuteNonQuery());
            }

            Assert.Equal(
                ReportingGenerationJobStates.Running,
                store.GetGenerationJob(organizationId, crashJob.GenerationId)!.State);
            Assert.Null(store.GetGenerationJob(organizationId, crashJob.GenerationId)!.OutputArtifactId);
            var staged = runs.AddReportGenerationArtifact(
                projectId,
                "report:project-status:xlsx",
                crashJob.GenerationId,
                "report.document",
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                "project-status.xlsx",
                Encoding.UTF8.GetBytes("staged output"),
                crashedAt,
                ArtifactStatus.Pending);
            Assert.Equal(ArtifactStatus.Pending, staged.Status);
            Assert.Empty(runs.ListProjectArtifacts(projectId));
            Assert.Null(runs.GetProjectArtifact(projectId, staged.ArtifactId, staged.Version));
            Assert.Equal(
                staged.ArtifactId,
                runs.FindReportGenerationArtifact(organizationId, projectId, crashJob.GenerationId)!.ArtifactId);
            Assert.True(
                store.GetSnapshotContent(organizationId, crashJob.GenerationId, DateTimeOffset.UtcNow)
                    is null);

            await using (var restarted = await StartLocalAsync(data, setup: false))
            {
                using var client = restarted.CreateClient();
                var completed = await WaitForStateAsync(
                    client,
                    $"/api/projects/{projectId}/reporting/generations/{crashJob.GenerationId}",
                    "completed");
                Assert.Equal(2, completed.GetProperty("attempts").GetInt32());
                Assert.Equal("report:project-status:xlsx", completed.GetProperty("outputArtifactId").GetString());
                var artifact = Assert.Single(runs.ListProjectArtifacts(projectId));
                Assert.Equal("report:project-status:xlsx", artifact.ArtifactId);
                Assert.Equal(1, artifact.Version);
                Assert.Equal(ArtifactStatus.Draft, artifact.Status);
                Assert.Equal(crashJob.GenerationId, artifact.ReportGenerationId);
                Assert.Equal(
                    completed.GetProperty("outputSha256").GetString(),
                    artifact.ContentHash);
                var cancelled = await WaitForStateAsync(
                    client,
                    $"/api/projects/{projectId}/reporting/generations/{cancelledJob.GenerationId}",
                    "cancelled");
                Assert.Equal(JsonValueKind.Null, cancelled.GetProperty("outputArtifactId").ValueKind);
                var denied = await WaitForStateAsync(
                    client,
                    $"/api/projects/{projectId}/reporting/generations/{deniedJob.GenerationId}",
                    "failed");
                Assert.Equal("report.generation.forbidden", denied.GetProperty("errorCode").GetString());
                var expired = await WaitForStateAsync(
                    client,
                    $"/api/projects/{projectId}/reporting/generations/{expiredJob.GenerationId}",
                    "failed");
                Assert.Equal("report.lease_expired", expired.GetProperty("errorCode").GetString());
                var failedAudit = await WaitForAuditEventsAsync(client, "report.generation.failed", 2);
                Assert.Contains(
                    failedAudit,
                    item => item.GetProperty("metadata").GetProperty("generationId").GetString()
                        == expiredJob.GenerationId);
                Assert.Single(runs.ListProjectArtifacts(projectId));
            }
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Reporting_terminal_lease_recovery_audit_is_durable_and_idempotent()
    {
        var data = TemporaryDirectory();
        try
        {
            var organizationId = OrganizationIds.LocalOrganization;
            string projectId;
            await using (var setup = await StartLocalAsync(data))
            {
                using var client = setup.CreateClient();
                projectId = await CreateProjectAsync(client, "Recovery audit project");
                await PublishProjectReportAsync(client, organizationId);
            }

            var store = new ReportingStore(Path.Combine(data, "reporting.db"));
            var crashedAt = DateTimeOffset.UtcNow.AddMinutes(-1);
            var failedJob = store.CreateGenerationJob(
                new ReportGenerationJobRequest(
                    organizationId,
                    projectId,
                    "project-status",
                    1,
                    "default-project",
                    1,
                    "xlsx",
                    "recovery-audit-failed-key",
                    "recovery-audit-failed-fingerprint",
                    MaxAttempts: 1),
                new ReportGenerationRequestInput(
                    RbacPrincipal.UserType,
                    UserIds.LocalOwner,
                    "Local owner",
                    null,
                    new Dictionary<string, string?>(),
                    crashedAt,
                    "UTC",
                    "en-US"),
                crashedAt).Job;
            var cancelledJob = store.CreateGenerationJob(
                new ReportGenerationJobRequest(
                    organizationId,
                    projectId,
                    "project-status",
                    1,
                    "default-project",
                    1,
                    "xlsx",
                    "recovery-audit-cancelled-key",
                    "recovery-audit-cancelled-fingerprint",
                    MaxAttempts: 1),
                new ReportGenerationRequestInput(
                    RbacPrincipal.UserType,
                    UserIds.LocalOwner,
                    "Local owner",
                    null,
                    new Dictionary<string, string?>(),
                    crashedAt,
                    "UTC",
                    "en-US"),
                crashedAt).Job;
            using (var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = Path.Combine(data, "reporting.db"),
                }.ToString()))
            {
                connection.Open();
                using var update = connection.CreateCommand();
                update.CommandText =
                    """
                    UPDATE report_generation_jobs
                    SET state = 'running',
                        attempts = 1,
                        lease_owner = 'crashed-worker',
                        lease_expires_at = $expired,
                        cancellation_requested = $cancelled,
                        started_at = $started,
                        updated_at = $started,
                        row_version = row_version + 1
                    WHERE organization_id = $org AND generation_id = $generation;
                    """;
                update.Parameters.AddWithValue("$expired", crashedAt.AddSeconds(10).ToString("O"));
                update.Parameters.AddWithValue("$started", crashedAt.ToString("O"));
                update.Parameters.AddWithValue("$org", organizationId);
                update.Parameters.AddWithValue("$cancelled", 0);
                update.Parameters.AddWithValue("$generation", failedJob.GenerationId);
                Assert.Equal(1, update.ExecuteNonQuery());
                update.Parameters["$cancelled"].Value = 1;
                update.Parameters["$generation"].Value = cancelledJob.GenerationId;
                Assert.Equal(1, update.ExecuteNonQuery());
            }

            Assert.Equal(
                2,
                store.RecoverExpiredGenerationJobs(organizationId, DateTimeOffset.UtcNow).Count);
            Assert.Equal(
                ReportingGenerationJobStates.Failed,
                store.GetGenerationJob(organizationId, failedJob.GenerationId)!.State);
            Assert.Equal(
                ReportingGenerationJobStates.Cancelled,
                store.GetGenerationJob(organizationId, cancelledJob.GenerationId)!.State);
            var pending = store.ListPendingGenerationAudits();
            Assert.Equal(2, pending.Count);
            var failedPending = Assert.Single(
                pending,
                item => item.GenerationId == failedJob.GenerationId);
            var cancelledPending = Assert.Single(
                pending,
                item => item.GenerationId == cancelledJob.GenerationId);
            var auditStore = new AuditStore(Path.Combine(data, "audit.db"));
            Assert.DoesNotContain(
                auditStore.Query(new AuditQuery(
                    EventType: ReportingAuditEvents.GenerationFailed,
                    Limit: 200)).Items,
                item => item.Metadata.GetProperty("generationId").GetString()
                    == failedJob.GenerationId);
            Assert.DoesNotContain(
                auditStore.Query(new AuditQuery(
                    EventType: ReportingAuditEvents.GenerationCancelled,
                    Limit: 200)).Items,
                item => item.Metadata.GetProperty("generationId").GetString()
                    == cancelledJob.GenerationId);

            await using (var restarted = await StartLocalAsync(data, setup: false))
            {
                using var client = restarted.CreateClient();
                var failedEvents = await WaitForAuditEventsAsync(
                    client,
                    ReportingAuditEvents.GenerationFailed,
                    1);
                var failedEvent = Assert.Single(
                    failedEvents,
                    item => item.GetProperty("metadata").GetProperty("generationId").GetString()
                        == failedJob.GenerationId);
                Assert.Equal(
                    failedPending.EventId,
                    failedEvent.GetProperty("eventId").GetString());
                Assert.Equal("failure", failedEvent.GetProperty("outcome").GetString());
                Assert.Equal(
                    "report.lease_expired",
                    failedEvent.GetProperty("metadata").GetProperty("errorCode").GetString());
                var cancelledEvents = await WaitForAuditEventsAsync(
                    client,
                    ReportingAuditEvents.GenerationCancelled,
                    1);
                var cancelledEvent = Assert.Single(
                    cancelledEvents,
                    item => item.GetProperty("metadata").GetProperty("generationId").GetString()
                        == cancelledJob.GenerationId);
                Assert.Equal(
                    cancelledPending.EventId,
                    cancelledEvent.GetProperty("eventId").GetString());
                Assert.Equal("success", cancelledEvent.GetProperty("outcome").GetString());
                Assert.Equal(
                    "cancelled",
                    cancelledEvent.GetProperty("metadata").GetProperty("outcome").GetString());
                Assert.Equal(
                    "lease_expired",
                    cancelledEvent.GetProperty("metadata").GetProperty("reasonCode").GetString());
                await WaitForOutboxEmptyAsync(store);

                ReinsertOutboxRow(data, failedPending);
                ReinsertOutboxRow(data, cancelledPending);
                await WaitForOutboxEmptyAsync(store);
                var replayedFailed = await WaitForAuditEventsAsync(
                    client,
                    ReportingAuditEvents.GenerationFailed,
                    1);
                Assert.Single(
                    replayedFailed,
                    item => item.GetProperty("metadata").GetProperty("generationId").GetString()
                        == failedJob.GenerationId);
                var replayedCancelled = await WaitForAuditEventsAsync(
                    client,
                    ReportingAuditEvents.GenerationCancelled,
                    1);
                Assert.Single(
                    replayedCancelled,
                    item => item.GetProperty("metadata").GetProperty("generationId").GetString()
                        == cancelledJob.GenerationId);
            }
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Reporting_reused_artifact_completion_audit_is_durable_and_idempotent()
    {
        var data = TemporaryDirectory();
        try
        {
            var organizationId = OrganizationIds.LocalOrganization;
            string projectId;
            string previousGenerationId;
            string outputArtifactId;
            int outputArtifactVersion;
            string outputSha;
            await using (var setup = await StartLocalAsync(data))
            {
                using var client = setup.CreateClient();
                projectId = await CreateProjectAsync(client, "Reuse audit project");
                await PublishProjectReportAsync(client, organizationId);
                using var accepted = await SendAsync(
                    client,
                    HttpMethod.Post,
                    $"/api/projects/{projectId}/reporting/generations",
                    new
                    {
                        reportKey = "project-status",
                        definitionVersion = 1,
                        templateKey = "default-project",
                        templateVersion = 1,
                        format = "xlsx",
                        parameters = new Dictionary<string, string?>(),
                        asOf = AsOf,
                        timeZone = "UTC",
                        locale = "en-US",
                    },
                    idempotencyKey: "reuse-audit-original-key");
                Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
                using var acceptedJson = JsonDocument.Parse(
                    await accepted.Content.ReadAsStringAsync());
                previousGenerationId = acceptedJson.RootElement
                    .GetProperty("generationId").GetString()!;
                var completed = await WaitForStateAsync(
                    client,
                    $"/api/projects/{projectId}/reporting/generations/{previousGenerationId}",
                    "completed");
                outputArtifactId = completed.GetProperty("outputArtifactId").GetString()!;
                outputArtifactVersion = completed.GetProperty("outputArtifactVersion").GetInt32();
                outputSha = completed.GetProperty("outputSha256").GetString()!;
            }

            var reportingStore = new ReportingStore(Path.Combine(data, "reporting.db"));
            var runs = new WorkflowRunStore(Path.Combine(data, "runs.db"));
            var projects = new ProjectStore(runs.DatabasePath);
            var rbac = new RbacService(
                new SecurityStore(Path.Combine(data, "app.db")),
                projects,
                runs);
            var publications = new ReportPublicationService(reportingStore);
            var artifacts = new ArtifactApi(runs, projects);
            var operations = new OperationsStore(Path.Combine(data, "operations.db"));
            var workflowApi = new WorkflowApiService(
                TestWorkflowPackages.AllDirectory,
                data,
                new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform));
            ReportingDataProviders CreateProviders(RbacPrincipal principal) =>
                new(
                    operations,
                    projects,
                    runs,
                    artifacts,
                    workflowApi,
                    new ReportingRbacDataAuthorizer(rbac, principal));
            ReportingGenerationService CreateService(AuditTrail audit) =>
                new(
                    reportingStore,
                    publications,
                    rbac,
                    runs,
                    artifacts,
                    audit,
                    data,
                    CreateProviders);

            var regenerateJob = reportingStore.CreateGenerationJob(
                new ReportGenerationJobRequest(
                    organizationId,
                    projectId,
                    "project-status",
                    1,
                    "default-project",
                    1,
                    "xlsx",
                    "reuse-audit-regenerate-key",
                    "reuse-audit-regenerate-fingerprint"),
                new ReportGenerationRequestInput(
                    RbacPrincipal.UserType,
                    UserIds.LocalOwner,
                    "Local owner",
                    null,
                    new Dictionary<string, string?>(),
                    AsOf,
                    "UTC",
                    "en-US",
                    ReportGenerationRequestKinds.Regenerate,
                    previousGenerationId),
                DateTimeOffset.UtcNow).Job;

            var crashingService = CreateService(new AuditTrail(null));
            Assert.Equal(1, crashingService.RunWorkerOnce("reuse-crash-worker"));
            var completedJob = reportingStore.GetGenerationJob(
                organizationId,
                regenerateJob.GenerationId)!;
            Assert.Equal(ReportingGenerationJobStates.Completed, completedJob.State);
            Assert.Equal(outputArtifactId, completedJob.OutputArtifactId);
            Assert.Equal(outputArtifactVersion, completedJob.OutputArtifactVersion);
            Assert.Equal(outputSha, completedJob.OutputSha256);
            var reusedArtifact = Assert.Single(runs.ListProjectArtifacts(projectId));
            Assert.Equal(outputArtifactId, reusedArtifact.ArtifactId);
            Assert.Equal(outputArtifactVersion, reusedArtifact.Version);
            var pending = Assert.Single(reportingStore.ListPendingGenerationAudits());
            Assert.Equal(regenerateJob.GenerationId, pending.GenerationId);
            Assert.Equal(ReportingAuditEvents.Generated, pending.EventType);
            Assert.Equal("render", pending.Action);
            Assert.Equal("success", pending.Outcome);
            var auditStore = new AuditStore(Path.Combine(data, "audit.db"));
            Assert.DoesNotContain(
                auditStore.Query(new AuditQuery(
                    EventType: ReportingAuditEvents.Generated,
                    Limit: 200)).Items,
                item => item.Metadata.GetProperty("generationId").GetString()
                    == regenerateJob.GenerationId);

            var recoveringService = CreateService(
                new AuditTrail(new AuditService(auditStore), data));
            Assert.Equal(0, recoveringService.RunWorkerOnce("reuse-audit-worker"));
            var auditEvents = auditStore.Query(new AuditQuery(
                EventType: ReportingAuditEvents.Generated,
                Limit: 200)).Items;
            var generated = Assert.Single(
                auditEvents,
                item => item.Metadata.GetProperty("generationId").GetString()
                    == regenerateJob.GenerationId);
            Assert.Equal(pending.EventId, generated.EventId);
            Assert.Equal(
                outputArtifactId,
                generated.Metadata.GetProperty("artifactId").GetString());
            Assert.Equal(
                outputArtifactVersion,
                generated.Metadata.GetProperty("artifactVersion").GetInt32());
            Assert.Equal(outputSha, generated.Metadata.GetProperty("outputHash").GetString());
            Assert.Empty(reportingStore.ListPendingGenerationAudits());

            ReinsertOutboxRow(data, pending);
            Assert.Equal(0, recoveringService.RunWorkerOnce("reuse-audit-replay-worker"));
            Assert.Empty(reportingStore.ListPendingGenerationAudits());
            var replayed = auditStore.Query(new AuditQuery(
                EventType: ReportingAuditEvents.Generated,
                Limit: 200)).Items;
            var replayEvent = Assert.Single(
                replayed,
                item => item.Metadata.GetProperty("generationId").GetString()
                    == regenerateJob.GenerationId);
            Assert.Equal(pending.EventId, replayEvent.EventId);

            ReinsertOutboxRow(
                data,
                pending with
                {
                    EventId = "aud_poison_replay_check",
                    Outcome = "cancelled",
                });
            Assert.Equal(0, recoveringService.RunWorkerOnce("reuse-audit-poison-worker"));
            Assert.Empty(reportingStore.ListPendingGenerationAudits());
            Assert.Single(
                auditStore.Query(new AuditQuery(
                    EventType: ReportingAuditEvents.Generated,
                    Limit: 200)).Items,
                item => item.Metadata.GetProperty("generationId").GetString()
                    == regenerateJob.GenerationId);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Reporting_worker_cancellation_before_render_audit_records_valid_outcome()
    {
        var data = TemporaryDirectory();
        try
        {
            var organizationId = OrganizationIds.LocalOrganization;
            var harness = new WorkerAuditHarness(
                data,
                await SeedPublishedReportsAsync(data));
            var job = CreateGenerationJob(
                harness.Store,
                organizationId,
                harness.ProjectId,
                "project-status",
                "xlsx",
                "worker-cancel-before-render-key");
            var service = harness.CreateService(() =>
                harness.Store.RequestGenerationCancellation(
                    organizationId,
                    job.GenerationId,
                    DateTimeOffset.UtcNow));

            Assert.Equal(1, service.RunWorkerOnce("worker-cancel-before-render"));
            var cancelled = harness.Store.GetGenerationJob(
                organizationId,
                job.GenerationId)!;
            Assert.Equal(ReportingGenerationJobStates.Cancelled, cancelled.State);
            Assert.Equal("report.generation.cancelled", cancelled.ErrorCode);
            var auditEvent = SingleReportingAuditEvent(
                harness.AuditStore,
                ReportingAuditEvents.GenerationCancelled,
                job.GenerationId);
            Assert.Equal("success", auditEvent.Outcome);
            Assert.Equal("cancel", auditEvent.Action);
            Assert.Equal(
                "cancelled",
                auditEvent.Metadata.GetProperty("outcome").GetString());
            Assert.Equal(
                "cancelled_before_render",
                auditEvent.Metadata.GetProperty("reasonCode").GetString());
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Reporting_worker_cancellation_during_render_audit_records_valid_outcome()
    {
        var data = TemporaryDirectory();
        try
        {
            var organizationId = OrganizationIds.LocalOrganization;
            var harness = new WorkerAuditHarness(
                data,
                await SeedPublishedReportsAsync(data));
            var job = CreateGenerationJob(
                harness.Store,
                organizationId,
                harness.ProjectId,
                "project-status",
                "xlsx",
                "worker-cancel-during-render-key");
            var service = harness.CreateService(() =>
            {
                harness.Store.RequestGenerationCancellation(
                    organizationId,
                    job.GenerationId,
                    DateTimeOffset.UtcNow);
                throw new ReportingValidationException(
                    "The requested report binding was not found.",
                    ReportingErrorCodes.BindingNotFound);
            });

            Assert.Equal(1, service.RunWorkerOnce("worker-cancel-during-render"));
            var cancelled = harness.Store.GetGenerationJob(
                organizationId,
                job.GenerationId)!;
            Assert.Equal(ReportingGenerationJobStates.Cancelled, cancelled.State);
            Assert.Equal("report.generation.cancelled", cancelled.ErrorCode);
            var auditEvent = SingleReportingAuditEvent(
                harness.AuditStore,
                ReportingAuditEvents.GenerationCancelled,
                job.GenerationId);
            Assert.Equal("success", auditEvent.Outcome);
            Assert.Equal("cancel", auditEvent.Action);
            Assert.Equal(
                "cancelled",
                auditEvent.Metadata.GetProperty("outcome").GetString());
            Assert.Equal(
                "cancelled_during_render",
                auditEvent.Metadata.GetProperty("reasonCode").GetString());
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Reporting_worker_failure_audit_records_valid_outcome()
    {
        var data = TemporaryDirectory();
        try
        {
            var organizationId = OrganizationIds.LocalOrganization;
            var harness = new WorkerAuditHarness(
                data,
                await SeedPublishedReportsAsync(data));
            var job = CreateGenerationJob(
                harness.Store,
                organizationId,
                harness.ProjectId,
                "project-status",
                "xlsx",
                "worker-failure-key");
            var service = harness.CreateService(() => throw new ReportingValidationException(
                "The requested report binding was not found.",
                ReportingErrorCodes.BindingNotFound));

            Assert.Equal(1, service.RunWorkerOnce("worker-failure"));
            var failed = harness.Store.GetGenerationJob(
                organizationId,
                job.GenerationId)!;
            Assert.Equal(ReportingGenerationJobStates.Failed, failed.State);
            Assert.Equal(ReportingErrorCodes.BindingNotFound, failed.ErrorCode);
            var auditEvent = SingleReportingAuditEvent(
                harness.AuditStore,
                ReportingAuditEvents.GenerationFailed,
                job.GenerationId);
            Assert.Equal("failure", auditEvent.Outcome);
            Assert.Equal("fail", auditEvent.Action);
            Assert.Equal(
                ReportingErrorCodes.BindingNotFound,
                auditEvent.Metadata.GetProperty("errorCode").GetString());
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Reporting_endpoint_cancellation_audit_records_valid_outcomes()
    {
        var data = TemporaryDirectory();
        try
        {
            var organizationId = OrganizationIds.LocalOrganization;
            var projectId = await SeedPublishedReportsAsync(data);
            var store = new ReportingStore(Path.Combine(data, "reporting.db"));
            var nowText = DateTimeOffset.UtcNow.ToString("O");
            var futureText = DateTimeOffset.UtcNow.AddMinutes(5).ToString("O");
            var queued = CreateGenerationJob(
                store,
                organizationId,
                projectId,
                "project-status",
                "xlsx",
                "endpoint-cancel-queued-key");
            var running = CreateGenerationJob(
                store,
                organizationId,
                projectId,
                "project-status",
                "xlsx",
                "endpoint-cancel-running-key");
            var organizationQueued = CreateGenerationJob(
                store,
                organizationId,
                projectId: null,
                "operations-status",
                "docx",
                "endpoint-cancel-organization-key");
            using (var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = Path.Combine(data, "reporting.db"),
                }.ToString()))
            {
                connection.Open();
                using var postpone = connection.CreateCommand();
                postpone.CommandText =
                    """
                    UPDATE report_generation_jobs
                    SET next_attempt_at = $future,
                        updated_at = $now,
                        row_version = row_version + 1
                    WHERE organization_id = $org AND generation_id = $generation;
                    """;
                postpone.Parameters.AddWithValue("$future", futureText);
                postpone.Parameters.AddWithValue("$now", nowText);
                postpone.Parameters.AddWithValue("$org", organizationId);
                postpone.Parameters.AddWithValue("$generation", queued.GenerationId);
                Assert.Equal(1, postpone.ExecuteNonQuery());
                postpone.Parameters["$generation"].Value = organizationQueued.GenerationId;
                Assert.Equal(1, postpone.ExecuteNonQuery());

                using var start = connection.CreateCommand();
                start.CommandText =
                    """
                    UPDATE report_generation_jobs
                    SET state = 'running',
                        attempts = 1,
                        lease_owner = 'endpoint-cancel-worker',
                        lease_expires_at = $future,
                        started_at = $now,
                        updated_at = $now,
                        row_version = row_version + 1
                    WHERE organization_id = $org AND generation_id = $generation;
                    """;
                start.Parameters.AddWithValue("$future", futureText);
                start.Parameters.AddWithValue("$now", nowText);
                start.Parameters.AddWithValue("$org", organizationId);
                start.Parameters.AddWithValue("$generation", running.GenerationId);
                Assert.Equal(1, start.ExecuteNonQuery());
            }

            await using var server = await StartLocalAsync(data, setup: false);
            using var client = server.CreateClient();
            using (var cancelQueued = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/projects/{projectId}/reporting/generations/{queued.GenerationId}/cancel",
                null))
            {
                Assert.Equal(HttpStatusCode.OK, cancelQueued.StatusCode);
                using var json = JsonDocument.Parse(
                    await cancelQueued.Content.ReadAsStringAsync());
                Assert.Equal(
                    "cancelled",
                    json.RootElement.GetProperty("state").GetString());
            }

            using (var cancelRunning = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/projects/{projectId}/reporting/generations/{running.GenerationId}/cancel",
                null))
            {
                Assert.Equal(HttpStatusCode.OK, cancelRunning.StatusCode);
                using var json = JsonDocument.Parse(
                    await cancelRunning.Content.ReadAsStringAsync());
                Assert.Equal(
                    "running",
                    json.RootElement.GetProperty("state").GetString());
                Assert.True(
                    json.RootElement.GetProperty("cancellationRequested").GetBoolean());
            }

            using (var cancelOrganization = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/generations/{organizationQueued.GenerationId}/cancel",
                null))
            {
                Assert.Equal(HttpStatusCode.OK, cancelOrganization.StatusCode);
                using var json = JsonDocument.Parse(
                    await cancelOrganization.Content.ReadAsStringAsync());
                Assert.Equal(
                    "cancelled",
                    json.RootElement.GetProperty("state").GetString());
            }

            var events = await WaitForAuditEventsAsync(
                client,
                ReportingAuditEvents.GenerationCancelled,
                3);
            AssertEndpointCancellationEvent(
                events,
                queued.GenerationId,
                "cancelled",
                "project");
            AssertEndpointCancellationEvent(
                events,
                running.GenerationId,
                "requested",
                "project");
            AssertEndpointCancellationEvent(
                events,
                organizationQueued.GenerationId,
                "cancelled",
                "organization");
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Reporting_generation_resolves_project_image_assets_and_rejects_missing_assets()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartLocalAsync(data);
            using var client = server.CreateClient();
            var projectId = await CreateProjectAsync(client, "Media project");
            var organizationId = OrganizationIds.LocalOrganization;
            var runs = new WorkflowRunStore(Path.Combine(data, "runs.db"));
            runs.AddReportGenerationArtifact(
                projectId,
                "logo-image",
                "gen_seed_logo",
                "report.image",
                "image/png",
                "logo.png",
                ReportingRendererTestSupport.PngBytes,
                DateTimeOffset.UtcNow,
                ArtifactStatus.Draft);
            using (var branding = await SendAsync(
                client,
                HttpMethod.Put,
                $"/api/organizations/{organizationId}/reporting/branding",
                ReportBrandingDefaults.Create(organizationId) with
                {
                    Logo = new ReportBrandingLogo(
                        "logo-image",
                        "image/png",
                        ReportingRendererTestSupport.PngBytes.Length,
                        "Company logo"),
                }))
            {
                Assert.Equal(HttpStatusCode.OK, branding.StatusCode);
            }

            using (var created = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/templates",
                Template(organizationId) with { Version = 0, LogoAssetId = "logo-image" }))
            {
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            }

            using (var published = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/templates/default-project/versions/1/publish",
                null))
            {
                Assert.Equal(HttpStatusCode.OK, published.StatusCode);
            }

            using (var created = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/definitions",
                ProjectDefinition(organizationId, "project-media") with
                {
                    Version = 0,
                    Sections =
                    [
                        new ReportSectionDefinition(ReportBlockKinds.Heading, Text: "Media report"),
                        new ReportSectionDefinition(
                            ReportBlockKinds.Image,
                            Title: "Logo",
                            Asset: "logo-image",
                            AltText: "Company logo"),
                        new ReportSectionDefinition(
                            ReportBlockKinds.Table,
                            Title: "Project",
                            BindingId: "projectInfo",
                            Columns: ["name", "status"]),
                    ],
                }))
            {
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            }

            using (var published = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/definitions/project-media/versions/1/publish",
                null))
            {
                Assert.Equal(HttpStatusCode.OK, published.StatusCode);
            }

            string generationId;
            using (var accepted = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/projects/{projectId}/reporting/generations",
                new
                {
                    reportKey = "project-media",
                    definitionVersion = 1,
                    templateKey = "default-project",
                    templateVersion = 1,
                    format = "xlsx",
                    parameters = new Dictionary<string, string?>(),
                    asOf = AsOf,
                    timeZone = "UTC",
                    locale = "en-US",
                },
                idempotencyKey: "media-key-1"))
            {
                Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
                using var json = JsonDocument.Parse(await accepted.Content.ReadAsStringAsync());
                generationId = json.RootElement.GetProperty("generationId").GetString()!;
            }

            await WaitForStateAsync(
                client,
                $"/api/projects/{projectId}/reporting/generations/{generationId}",
                "completed");
            using (var download = await client.GetAsync(
                $"/api/projects/{projectId}/reporting/generations/{generationId}/download"))
            {
                Assert.Equal(HttpStatusCode.OK, download.StatusCode);
                using var archive = new ZipArchive(
                    new MemoryStream(await download.Content.ReadAsByteArrayAsync()),
                    ZipArchiveMode.Read);
                Assert.Contains(
                    archive.Entries,
                    entry => entry.FullName.StartsWith("xl/media/", StringComparison.Ordinal));
            }

            using (var branding = await SendAsync(
                client,
                HttpMethod.Put,
                $"/api/organizations/{organizationId}/reporting/branding",
                ReportBrandingDefaults.Create(organizationId) with
                {
                    Logo = new ReportBrandingLogo(
                        "missing-logo",
                        "image/png",
                        123,
                        "Missing logo"),
                }))
            {
                Assert.Equal(HttpStatusCode.OK, branding.StatusCode);
            }

            using (var created = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/templates",
                Template(organizationId) with
                {
                    TemplateKey = "missing-logo-template",
                    Version = 0,
                    LogoAssetId = "missing-logo",
                }))
            {
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            }

            using (var published = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/templates/missing-logo-template/versions/1/publish",
                null))
            {
                Assert.Equal(HttpStatusCode.OK, published.StatusCode);
            }

            using (var created = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/definitions",
                ProjectDefinition(organizationId, "missing-media") with
                {
                    Version = 0,
                    Template = new ReportTemplateReference("missing-logo-template", 1),
                }))
            {
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            }

            using (var published = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/definitions/missing-media/versions/1/publish",
                null))
            {
                Assert.Equal(HttpStatusCode.OK, published.StatusCode);
            }

            string missingId;
            using (var accepted = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/projects/{projectId}/reporting/generations",
                new
                {
                    reportKey = "missing-media",
                    definitionVersion = 1,
                    templateKey = "missing-logo-template",
                    templateVersion = 1,
                    format = "xlsx",
                    parameters = new Dictionary<string, string?>(),
                    asOf = AsOf,
                    timeZone = "UTC",
                    locale = "en-US",
                },
                idempotencyKey: "media-key-2"))
            {
                Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
                using var json = JsonDocument.Parse(await accepted.Content.ReadAsStringAsync());
                missingId = json.RootElement.GetProperty("generationId").GetString()!;
            }

            var missing = await WaitForStateAsync(
                client,
                $"/api/projects/{projectId}/reporting/generations/{missingId}",
                "failed");
            Assert.Equal("report.document.asset-missing", missing.GetProperty("errorCode").GetString());
            Assert.Equal(JsonValueKind.Null, missing.GetProperty("outputArtifactId").ValueKind);
        }
        finally
        {
            Delete(data);
        }
    }

    private static async Task<string> SeedPublishedReportsAsync(string data)
    {
        var organizationId = OrganizationIds.LocalOrganization;
        await using var setup = await StartLocalAsync(data);
        using var client = setup.CreateClient();
        var projectId = await CreateProjectAsync(client, "Audit outcome project");
        await PublishProjectReportAsync(client, organizationId);
        using (var created = await SendAsync(
            client,
            HttpMethod.Post,
            $"/api/organizations/{organizationId}/reporting/definitions",
            OrganizationDefinition(organizationId) with { Version = 0 }))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        using (var published = await SendAsync(
            client,
            HttpMethod.Post,
            $"/api/organizations/{organizationId}/reporting/definitions/operations-status/versions/1/publish",
            null))
        {
            Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        }

        return projectId;
    }

    private static ReportGenerationJobRecord CreateGenerationJob(
        ReportingStore store,
        string organizationId,
        string? projectId,
        string reportKey,
        string format,
        string idempotencyKey) =>
        store.CreateGenerationJob(
            new ReportGenerationJobRequest(
                organizationId,
                projectId,
                reportKey,
                1,
                "default-project",
                1,
                format,
                idempotencyKey,
                $"{idempotencyKey}-fingerprint",
                MaxAttempts: 1),
            new ReportGenerationRequestInput(
                RbacPrincipal.UserType,
                UserIds.LocalOwner,
                "Local owner",
                null,
                new Dictionary<string, string?>(),
                AsOf,
                "UTC",
                "en-US"),
            DateTimeOffset.UtcNow).Job;

    private static AuditEventRecord SingleReportingAuditEvent(
        AuditStore auditStore,
        string eventType,
        string generationId) =>
        Assert.Single(
            auditStore.Query(new AuditQuery(
                EventType: eventType,
                Limit: 200)).Items,
            item => item.Metadata.GetProperty("generationId").GetString()
                == generationId);

    private static void AssertEndpointCancellationEvent(
        List<JsonElement> events,
        string generationId,
        string metadataOutcome,
        string scopeKind)
    {
        var auditEvent = Assert.Single(
            events,
            item => item.GetProperty("metadata").GetProperty("generationId")
                    .GetString() == generationId);
        Assert.Equal("success", auditEvent.GetProperty("outcome").GetString());
        Assert.Equal("cancel", auditEvent.GetProperty("action").GetString());
        var metadata = auditEvent.GetProperty("metadata");
        Assert.Equal(metadataOutcome, metadata.GetProperty("outcome").GetString());
        Assert.Equal(scopeKind, metadata.GetProperty("scopeKind").GetString());
        Assert.Equal("user_requested", metadata.GetProperty("reasonCode").GetString());
    }

    private sealed class WorkerAuditHarness
    {
        private readonly RbacService _rbac;
        private readonly WorkflowRunStore _runs;
        private readonly ProjectStore _projects;
        private readonly ArtifactApi _artifacts;

        public WorkerAuditHarness(string data, string projectId)
        {
            Data = data;
            ProjectId = projectId;
            Store = new ReportingStore(Path.Combine(data, "reporting.db"));
            _runs = new WorkflowRunStore(Path.Combine(data, "runs.db"));
            _projects = new ProjectStore(_runs.DatabasePath);
            _rbac = new RbacService(
                new SecurityStore(Path.Combine(data, "app.db")),
                _projects,
                _runs);
            _artifacts = new ArtifactApi(_runs, _projects);
            AuditStore = new AuditStore(Path.Combine(data, "audit.db"));
        }

        public string Data { get; }
        public string ProjectId { get; }
        public ReportingStore Store { get; }
        public AuditStore AuditStore { get; }

        public ReportingGenerationService CreateService(Action onProjectAuthorized)
        {
            var publications = new ReportPublicationService(Store);
            var operations = new OperationsStore(Path.Combine(Data, "operations.db"));
            var workflowApi = new WorkflowApiService(
                TestWorkflowPackages.AllDirectory,
                Data,
                new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform));
            ReportingDataProviders CreateProviders(RbacPrincipal _) =>
                new(
                    operations,
                    _projects,
                    _runs,
                    _artifacts,
                    workflowApi,
                    new CallbackReportDataAuthorizer(onProjectAuthorized));
            return new ReportingGenerationService(
                Store,
                publications,
                _rbac,
                _runs,
                _artifacts,
                new AuditTrail(new AuditService(AuditStore)),
                Data,
                CreateProviders);
        }
    }

    private sealed class CallbackReportDataAuthorizer : IReportDataAuthorizer
    {
        private readonly Action _onProjectAuthorized;

        public CallbackReportDataAuthorizer(Action onProjectAuthorized) =>
            _onProjectAuthorized = onProjectAuthorized;

        public void DemandOrganization(string organizationId)
        {
        }

        public void DemandProject(string organizationId, string projectId) =>
            _onProjectAuthorized();
    }

    private static async Task PublishProjectReportAsync(
        HttpClient client,
        string organizationId)
    {
        using (var created = await SendAsync(
            client,
            HttpMethod.Post,
            $"/api/organizations/{organizationId}/reporting/templates",
            Template(organizationId) with { Version = 0 }))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        using (var published = await SendAsync(
            client,
            HttpMethod.Post,
            $"/api/organizations/{organizationId}/reporting/templates/default-project/versions/1/publish",
            null))
        {
            Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        }

        using (var created = await SendAsync(
            client,
            HttpMethod.Post,
            $"/api/organizations/{organizationId}/reporting/definitions",
            ProjectDefinition(organizationId, "project-status") with { Version = 0 }))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        using (var published = await SendAsync(
            client,
            HttpMethod.Post,
            $"/api/organizations/{organizationId}/reporting/definitions/project-status/versions/1/publish",
            null))
        {
            Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        }
    }

    private static void ReinsertOutboxRow(
        string dataDirectory,
        ReportGenerationAuditOutboxRecord row)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(dataDirectory, "reporting.db"),
            }.ToString());
        connection.Open();
        using var insert = connection.CreateCommand();
        insert.CommandText =
            """
            INSERT INTO report_generation_audit_outbox (
                organization_id, event_id, generation_id, event_type, action,
                outcome, metadata_json, occurred_at, created_at)
            VALUES (
                $organization, $event, $generation, $eventType, $action,
                $outcome, $metadata, $occurred, $created);
            """;
        insert.Parameters.AddWithValue("$organization", row.OrganizationId);
        insert.Parameters.AddWithValue("$event", row.EventId);
        insert.Parameters.AddWithValue("$generation", row.GenerationId);
        insert.Parameters.AddWithValue("$eventType", row.EventType);
        insert.Parameters.AddWithValue("$action", row.Action);
        insert.Parameters.AddWithValue("$outcome", row.Outcome);
        insert.Parameters.AddWithValue("$metadata", row.MetadataJson);
        insert.Parameters.AddWithValue(
            "$occurred",
            row.OccurredAt.ToUniversalTime().ToString(
                "O",
                System.Globalization.CultureInfo.InvariantCulture));
        insert.Parameters.AddWithValue(
            "$created",
            row.CreatedAt.ToUniversalTime().ToString(
                "O",
                System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(1, insert.ExecuteNonQuery());
    }

    private static async Task WaitForOutboxEmptyAsync(ReportingStore store)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (store.ListPendingGenerationAudits().Count == 0)
            {
                return;
            }

            await Task.Delay(50);
        }

        throw new InvalidOperationException("The reporting audit outbox did not drain.");
    }

    private static async Task<WebServerHandle> StartLocalAsync(
        string data,
        bool setup = true)
    {
        var server = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
            UiDirectory = Path.Combine(data, "no-ui"),
        });
        if (!setup)
        {
            return server;
        }

        using var client = server.CreateClient();
        using var response = await client.PostAsJsonAsync(
            "/api/auth/setup",
            new
            {
                token = server.SetupToken,
                name = "owner",
                password = "correct horse battery",
            });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return server;
    }

    private static async Task<string> CreateProjectAsync(HttpClient client, string name)
    {
        using var response = await client.PostAsJsonAsync("/api/projects", new { name });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("projectId").GetString()!;
    }

    private static async Task<JsonElement> WaitForStateAsync(
        HttpClient client,
        string path,
        string state)
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            using var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if (document.RootElement.GetProperty("state").GetString() == state)
            {
                return document.RootElement.Clone();
            }

            await Task.Delay(100);
        }

        throw new InvalidOperationException($"The generation did not reach state '{state}'.");
    }

    private static async Task<List<JsonElement>> WaitForAuditEventsAsync(
        HttpClient client,
        string eventType,
        int minimum)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var items = await AuditAsync(client, eventType);
            if (items.Count >= minimum)
            {
                return items;
            }

            await Task.Delay(100);
        }

        throw new InvalidOperationException(
            $"Audit events '{eventType}' did not reach {minimum}.");
    }

    private static async Task<List<JsonElement>> AuditAsync(
        HttpClient client,
        string eventType)
    {
        using var response = await client.GetAsync(
            $"/api/audit/events?eventType={Uri.EscapeDataString(eventType)}&limit=200");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("items")
            .EnumerateArray()
            .Select(item => item.Clone())
            .ToList();
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string? csrf = null,
        string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (csrf is not null)
        {
            request.Headers.Add("X-CSRF-Token", csrf);
        }

        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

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

    private static ReportTemplate Template(string organizationId) =>
        new(
            ReportingSchemaVersions.Template,
            organizationId,
            "default-project",
            1,
            ReportDefinitionStatuses.Draft,
            "Default project template",
            new ReportPageSettings(),
            new ReportTypography(["Segoe UI", "Arial", "sans-serif"]),
            HeaderText: null,
            FooterText: "Confidential report",
            LogoAssetId: null,
            AllowedBlocks: ReportBlockKinds.All.ToArray());

    private static ReportDefinition ProjectDefinition(
        string organizationId,
        string reportKey) =>
        new(
            ReportingSchemaVersions.Definition,
            organizationId,
            reportKey,
            1,
            ReportDefinitionStatuses.Draft,
            "Project status report",
            new ReportScope(ReportScopeKinds.Project),
            [ReportFormats.Xlsx, ReportFormats.Docx],
            [],
            [
                new ReportBinding(
                    "projectInfo",
                    "project.metadata",
                    new Dictionary<string, string?>()),
            ],
            [
                new ReportSectionDefinition(ReportBlockKinds.Heading, Text: "Project status"),
                new ReportSectionDefinition(
                    ReportBlockKinds.KeyValue,
                    Title: "Summary",
                    BindingId: "projectInfo",
                    Columns: ["name", "status"]),
                new ReportSectionDefinition(
                    ReportBlockKinds.Table,
                    Title: "Project",
                    BindingId: "projectInfo",
                    Columns: ["name", "status"]),
                new ReportSectionDefinition(
                    ReportBlockKinds.Lineage,
                    Title: "Lineage"),
            ],
            new ReportTemplateReference("default-project", 1));

    private static ReportDefinition OrganizationDefinition(string organizationId) =>
        new(
            ReportingSchemaVersions.Definition,
            organizationId,
            "operations-status",
            1,
            ReportDefinitionStatuses.Draft,
            "Operations status report",
            new ReportScope(ReportScopeKinds.Organization),
            [ReportFormats.Docx],
            [],
            [
                new ReportBinding(
                    "summary",
                    "operations.summary",
                    new Dictionary<string, string?>()),
            ],
            [
                new ReportSectionDefinition(ReportBlockKinds.Heading, Text: "Operations status"),
                new ReportSectionDefinition(
                    ReportBlockKinds.Metrics,
                    Title: "Counts",
                    BindingId: "summary",
                    Metrics: ["primary_value"]),
                new ReportSectionDefinition(
                    ReportBlockKinds.Table,
                    Title: "Summary rows",
                    BindingId: "summary",
                    Columns: ["key", "label", "primary_value", "time_zone"]),
                new ReportSectionDefinition(
                    ReportBlockKinds.Lineage,
                    Title: "Lineage"),
            ],
            new ReportTemplateReference("default-project", 1));

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-reporting-generation-{Guid.NewGuid():N}");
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
