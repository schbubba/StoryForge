using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web.Artifacts;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Artifacts;

namespace StoryForge.Tests;

/// <summary>
/// Generated project documents and the separate organization document
/// boundary in the shared artifact store.
/// </summary>
public sealed class OrganizationDocumentBoundaryTests
{
    private static readonly DateTimeOffset CreatedAt =
        new(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Report_generation_artifact_adds_project_version_without_workflow_origin()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Reporting project", null);
            var firstBytes = Encoding.UTF8.GetBytes("%PDF-1.4 first report");
            var first = store.AddReportGenerationArtifact(
                project.ProjectId,
                "client-report",
                "gen_001",
                "report",
                "application/pdf",
                "Client status.pdf",
                firstBytes,
                CreatedAt);

            Assert.Equal(project.ProjectId, first.ProjectId);
            Assert.Equal("client-report", first.ArtifactId);
            Assert.Equal(1, first.Version);
            Assert.Equal("report", first.ArtifactType);
            Assert.Equal(ArtifactStatus.Draft, first.Status);
            Assert.Equal(ArtifactProducerKinds.ReportGeneration, first.ProducerKind);
            Assert.Equal("gen_001", first.ReportGenerationId);
            Assert.Null(first.RunId);
            Assert.Null(first.StepId);
            Assert.Null(first.Attempt);
            Assert.Equal("application/pdf", first.MediaType);
            Assert.Equal(firstBytes.LongLength, first.ByteLength);
            Assert.Equal("Client status.pdf", first.FileName);
            Assert.Equal(
                Convert.ToHexString(SHA256.HashData(firstBytes)).ToLowerInvariant(),
                first.ContentHash);
            Assert.StartsWith(
                $"projects/{project.ProjectId}/artifacts/",
                first.RelativePath,
                StringComparison.Ordinal);
            Assert.False(Path.IsPathRooted(first.RelativePath));
            Assert.True(File.Exists(Path.Combine(
                root,
                first.RelativePath.Replace('/', Path.DirectorySeparatorChar))));

            var secondBytes = Encoding.UTF8.GetBytes("%PDF-1.4 second report");
            var second = store.AddReportGenerationArtifact(
                project.ProjectId,
                "client-report",
                "gen_002",
                "report",
                "application/pdf",
                "Client status.pdf",
                secondBytes,
                CreatedAt.AddMinutes(1));
            Assert.Equal(2, second.Version);
            var parent = Assert.Single(
                store.ArtifactParents(project.ProjectId, "client-report", 2));
            Assert.Equal(1, parent.ParentVersion);

            var api = new ArtifactApi(store, projects);
            var list = api.List(project.ProjectId)!;
            var family = Assert.Single(
                list.Families,
                item => item.ArtifactId == "client-report");
            Assert.Equal(2, family.Versions.Count);
            Assert.Equal(string.Empty, family.Versions[0].RunId);
            Assert.Equal(string.Empty, family.Versions[0].StepId);
            Assert.Equal(0, family.Versions[0].Attempt);
            Assert.Equal("Client status.pdf", family.Versions[1].FileName);

            var detail = api.Get(project.ProjectId, "client-report", 2)!;
            Assert.Equal(string.Empty, detail.RunId);
            Assert.Equal(string.Empty, detail.StepId);
            Assert.Equal(0, detail.Attempt);
            Assert.Equal("Client status.pdf", detail.FileName);
            Assert.Contains(
                "/api/artifacts/client-report/versions/2/content?projectId=",
                detail.ContentLink,
                StringComparison.Ordinal);
            var content = api.Content(project.ProjectId, "client-report", 2);
            Assert.NotNull(content);
            Assert.Equal(secondBytes, content!.Bytes);
            Assert.Equal("application/pdf", content.MediaType);
            Assert.Equal("Client status.pdf", content.FileName);

            var reviews = new ArtifactReviewApi(store, projects);
            var decision = reviews.Decide(
                "client-report",
                2,
                project.ProjectId,
                new ArtifactDecisionRequestDto("approved", "Checked", "reviewer"));
            Assert.NotNull(decision);
            Assert.Equal("approved", decision!.Decision);
            Assert.Equal(
                "approved",
                store.GetArtifactDecision(project.ProjectId, "client-report", 2)!.Decision);
            var rating = reviews.Rate(
                "client-report",
                2,
                project.ProjectId,
                new ArtifactRatingRequestDto(4, "Good", "reviewer"));
            Assert.NotNull(rating);
            Assert.Equal(4, rating!.Score);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Report_generation_artifact_rejects_invalid_inputs()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Validation", null);
            var bytes = Encoding.UTF8.GetBytes("data");

            Assert.ThrowsAny<ArgumentException>(() => store.AddReportGenerationArtifact(
                project.ProjectId,
                "",
                "gen_1",
                "report",
                "application/pdf",
                "report.pdf",
                bytes,
                CreatedAt));
            Assert.ThrowsAny<ArgumentException>(() => store.AddReportGenerationArtifact(
                project.ProjectId,
                "report-family",
                "",
                "report",
                "application/pdf",
                "report.pdf",
                bytes,
                CreatedAt));
            Assert.ThrowsAny<ArgumentException>(() => store.AddReportGenerationArtifact(
                project.ProjectId,
                "report-family",
                "gen_1",
                "",
                "application/pdf",
                "report.pdf",
                bytes,
                CreatedAt));
            Assert.ThrowsAny<ArgumentException>(() => store.AddReportGenerationArtifact(
                project.ProjectId,
                "report-family",
                "gen_1",
                "report",
                "application/pdf",
                "../report.pdf",
                bytes,
                CreatedAt));
            Assert.ThrowsAny<ArgumentException>(() => store.AddReportGenerationArtifact(
                project.ProjectId,
                "report-family",
                "gen_1",
                "report",
                "application/pdf",
                "nested/report.pdf",
                bytes,
                CreatedAt));
            Assert.ThrowsAny<ArgumentException>(() => store.AddReportGenerationArtifact(
                "missing-project",
                "report-family",
                "gen_1",
                "report",
                "application/pdf",
                "report.pdf",
                bytes,
                CreatedAt));
            Assert.Equal(0, store.CountProjectArtifacts(project.ProjectId));
            Assert.False(Directory.Exists(Path.Combine(root, "projects", "missing-project")));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Organization_document_boundary_isolates_owner_scope()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Project docs", null);
            RevisionFixture.Seed(
                store,
                project.ProjectId,
                "run_a",
                "outline",
                """{"title":"Workflow"}""");
            var projectFamily = WorkflowRunStore.FamilyId("artifact-test", "outline");

            var firstBytes = Encoding.UTF8.GetBytes("%PDF-1.4 org A first");
            var first = store.AddOrganizationDocumentVersion(
                "org_a",
                "q4-report",
                "gen_a1",
                "report",
                "application/pdf",
                "Q4 report.pdf",
                firstBytes,
                CreatedAt);
            Assert.Equal("org_a", first.OrganizationId);
            Assert.Equal(1, first.Version);
            Assert.Equal(ArtifactProducerKinds.ReportGeneration, first.ProducerKind);
            Assert.Equal("gen_a1", first.ReportGenerationId);
            Assert.Equal("application/pdf", first.MediaType);
            Assert.Equal(firstBytes.LongLength, first.ByteLength);
            Assert.Equal("Q4 report.pdf", first.FileName);
            Assert.Equal(
                Convert.ToHexString(SHA256.HashData(firstBytes)).ToLowerInvariant(),
                first.ContentHash);
            Assert.StartsWith(
                "organizations/org_a/documents/",
                first.RelativePath,
                StringComparison.Ordinal);
            Assert.False(Path.IsPathRooted(first.RelativePath));
            Assert.DoesNotContain(root, first.RelativePath, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(
                root,
                first.RelativePath.Replace('/', Path.DirectorySeparatorChar))));

            var secondBytes = Encoding.UTF8.GetBytes("%PDF-1.4 org A second");
            var second = store.AddOrganizationDocumentVersion(
                "org_a",
                "q4-report",
                "gen_a2",
                "report",
                "application/pdf",
                "Q4 report.pdf",
                secondBytes,
                CreatedAt.AddMinutes(1));
            Assert.Equal(2, second.Version);

            var otherOrgBytes = Encoding.UTF8.GetBytes("%PDF-1.4 org B");
            var otherOrg = store.AddOrganizationDocumentVersion(
                "org_b",
                "q4-report",
                "gen_b1",
                "report",
                "application/pdf",
                "Q4 report B.pdf",
                otherOrgBytes,
                CreatedAt);
            Assert.Equal("org_b", otherOrg.OrganizationId);
            Assert.Equal(1, otherOrg.Version);
            Assert.Equal("gen_b1", otherOrg.ReportGenerationId);
            store.AddOrganizationDocumentVersion(
                "org_a",
                "org-a-only",
                "gen_a3",
                "report",
                "text/plain",
                "notes.txt",
                Encoding.UTF8.GetBytes("org A only"),
                CreatedAt);
            store.AddOrganizationDocumentVersion(
                "org_b",
                "org-b-only",
                "gen_b2",
                "report",
                "text/plain",
                "notes.txt",
                Encoding.UTF8.GetBytes("org B only"),
                CreatedAt);

            Assert.Equal(3, store.CountOrganizationDocuments("org_a"));
            Assert.Equal(2, store.CountOrganizationDocuments("org_b"));
            Assert.Equal(2, store.CountOrganizationDocumentFamilies("org_a"));
            Assert.Equal(2, store.CountOrganizationDocumentFamilies("org_b"));
            Assert.Null(store.GetOrganizationDocument("org_a", "q4-report", 3));
            Assert.Null(store.GetOrganizationDocument("org_b", "q4-report", 2));
            Assert.Null(store.GetOrganizationDocument("org_b", "org-a-only", 1));
            Assert.Null(store.GetOrganizationDocument("org_a", "org-b-only", 1));
            Assert.Equal("gen_a1", store.GetOrganizationDocument("org_a", "q4-report", 1)!
                .ReportGenerationId);
            Assert.Equal("gen_b1", store.GetOrganizationDocument("org_b", "q4-report", 1)!
                .ReportGenerationId);
            Assert.DoesNotContain(
                store.ListOrganizationDocuments("org_a"),
                document => document.ArtifactId == "org-b-only");
            Assert.DoesNotContain(
                store.ListOrganizationDocuments("org_b"),
                document => document.ArtifactId == "org-a-only");

            // Project and organization rows never cross each other's reads.
            Assert.Null(store.GetOrganizationDocument("org_a", projectFamily, 1));
            Assert.Null(store.GetProjectArtifact(project.ProjectId, "org-a-only", 1));
            Assert.Null(store.GetProjectArtifact(project.ProjectId, "q4-report", 1));
            Assert.Equal(1, store.CountProjectArtifacts(project.ProjectId));
            var projectRows = store.ListProjectArtifacts(project.ProjectId);
            var projectRow = Assert.Single(projectRows);
            Assert.Equal(projectFamily, projectRow.ArtifactId);
            Assert.Equal(ArtifactProducerKinds.WorkflowStep, projectRow.ProducerKind);
            Assert.DoesNotContain(
                store.ListOrganizationDocuments("org_a"),
                document => document.ArtifactId == projectFamily);
            Assert.Empty(store.FindArtifacts("org-a-only", 1));
            var foundProject = Assert.Single(store.FindArtifacts(projectFamily, 1));
            Assert.Equal(project.ProjectId, foundProject.ProjectId);

            using (var connection = new SqliteConnection($"Data Source={database}"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    SELECT project_id, organization_id, producer_kind, run_id,
                           step_id, attempt
                    FROM project_artifacts
                    WHERE organization_id = 'org_a' AND artifact_id = 'q4-report'
                      AND version = 1;
                    """;
                using var reader = command.ExecuteReader();
                Assert.True(reader.Read());
                Assert.True(reader.IsDBNull(0));
                Assert.Equal("org_a", reader.GetString(1));
                Assert.Equal(ArtifactProducerKinds.ReportGeneration, reader.GetString(2));
                Assert.True(reader.IsDBNull(3));
                Assert.True(reader.IsDBNull(4));
                Assert.True(reader.IsDBNull(5));
            }

            var api = new OrganizationDocumentApi(store);
            var list = api.List("org_a");
            Assert.Equal("org_a", list.OrganizationId);
            Assert.Equal(2, list.Total);
            Assert.False(list.HasMore);
            var family = Assert.Single(
                list.Families,
                item => item.ArtifactId == "q4-report");
            Assert.Equal(2, family.Versions.Count);
            var firstFamilyPage = api.List("org_a", limit: 1, offset: 0);
            Assert.Single(firstFamilyPage.Families);
            Assert.True(firstFamilyPage.HasMore);
            var secondFamilyPage = api.List("org_a", limit: 1, offset: 1);
            var completeFamily = Assert.Single(secondFamilyPage.Families);
            Assert.Equal("q4-report", completeFamily.ArtifactId);
            Assert.Equal(2, completeFamily.Versions.Count);
            Assert.False(secondFamilyPage.HasMore);
            Assert.All(family.Versions, version =>
            {
                Assert.Equal("org_a", version.OrganizationId);
                Assert.Equal(ArtifactProducerKinds.ReportGeneration, version.ProducerKind);
                Assert.Equal("Q4 report.pdf", version.FileName);
            });
            var listJson = JsonSerializer.Serialize(list);
            Assert.DoesNotContain(root, listJson, StringComparison.Ordinal);
            Assert.DoesNotContain("organizations/", listJson, StringComparison.Ordinal);

            var detail = api.Get("org_a", "q4-report", 2)!;
            Assert.Equal(
                "/api/organizations/org_a/documents/q4-report/versions/2/content",
                detail.ContentLink);
            Assert.DoesNotContain(root, JsonSerializer.Serialize(detail), StringComparison.Ordinal);
            Assert.Null(api.Get("org_b", "q4-report", 2));
            Assert.Null(api.Get("org_a", projectFamily, 1));
            Assert.Null(api.Content("org_a", projectFamily, 1));
            Assert.Null(api.Content("org_b", "org-a-only", 1));
            var content = api.Content("org_a", "q4-report", 1);
            Assert.NotNull(content);
            Assert.Equal(firstBytes, content!.Bytes);
            Assert.Equal("application/pdf", content.MediaType);
            Assert.Equal("Q4 report.pdf", content.FileName);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Organization_boundary_rejects_unsafe_ids_names_and_traversal_paths()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            var store = new WorkflowRunStore(database);
            var bytes = Encoding.UTF8.GetBytes("data");
            foreach (var organizationId in new[] { "", "../org_a", "org/a", "org a", "-org" })
            {
                Assert.ThrowsAny<ArgumentException>(() =>
                    store.AddOrganizationDocumentVersion(
                        organizationId,
                        "report-family",
                        "gen_1",
                        "report",
                        "application/pdf",
                        "report.pdf",
                        bytes,
                        CreatedAt));
            }

            foreach (var fileName in new[] { "../evil.pdf", "dir/evil.pdf", "..", "a\\b.pdf" })
            {
                Assert.ThrowsAny<ArgumentException>(() =>
                    store.AddOrganizationDocumentVersion(
                        "org_safe",
                        "report-family",
                        "gen_1",
                        "report",
                        "application/pdf",
                        fileName,
                        bytes,
                        CreatedAt));
            }

            Assert.False(Directory.Exists(Path.Combine(root, "organizations")));

            using (var connection = new SqliteConnection($"Data Source={database}"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    INSERT INTO project_artifacts (
                        project_id, organization_id, artifact_id, version,
                        artifact_type, status, content_hash, run_id, step_id,
                        attempt, created_at, slot, producer_kind,
                        report_generation_id, media_type, byte_length,
                        relative_path, file_name)
                    VALUES (
                        NULL, 'org_safe', 'evil-path', 1, 'report', 'draft', NULL,
                        NULL, NULL, NULL, $created, '', 'report_generation',
                        'gen_evil', 'text/plain', 4, '../outside.txt', 'evil.txt');
                    """;
                command.Parameters.AddWithValue("$created", CreatedAt.ToString("O"));
                command.ExecuteNonQuery();
            }

            File.WriteAllText(Path.Combine(root, "outside.txt"), "data");
            var api = new OrganizationDocumentApi(store);
            Assert.NotNull(api.Get("org_safe", "evil-path", 1));
            Assert.Null(api.Content("org_safe", "evil-path", 1));
            Assert.ThrowsAny<ArgumentException>(() => api.List("bad/org"));
            Assert.ThrowsAny<ArgumentException>(() => api.Content("bad/org", "x", 1));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Concurrent_writers_allocate_distinct_document_versions()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            var seedStore = new WorkflowRunStore(database);
            var project = new ProjectStore(database).Create("Concurrent reports", null);
            Assert.Equal(0, seedStore.CountOrganizationDocuments("org_race"));

            var organizationStores = Enumerable.Range(0, 2)
                .Select(_ => new WorkflowRunStore(database))
                .ToArray();
            var organizationTasks = organizationStores.Select((candidate, index) => Task.Run(() =>
                candidate.AddOrganizationDocumentVersion(
                    "org_race",
                    "race-report",
                    $"gen_org_{index}",
                    "report",
                    "text/plain",
                    "race.txt",
                    Encoding.UTF8.GetBytes($"organization document {index}"),
                    CreatedAt.AddSeconds(index)))).ToArray();
            var organizationResults = await Task.WhenAll(organizationTasks);
            Assert.Equal(
                new[] { 1, 2 },
                organizationResults.Select(result => result.Version).OrderBy(version => version).ToArray());
            Assert.Equal(2, seedStore.CountOrganizationDocuments("org_race"));
            var organizationApi = new OrganizationDocumentApi(seedStore);
            foreach (var result in organizationResults)
            {
                var content = organizationApi.Content("org_race", "race-report", result.Version);
                Assert.NotNull(content);
                Assert.Equal(result.ByteLength, content!.Bytes.LongLength);
                Assert.Equal(
                    result.ContentHash,
                    Convert.ToHexString(SHA256.HashData(content.Bytes)).ToLowerInvariant());
            }

            var projectStores = Enumerable.Range(0, 2)
                .Select(_ => new WorkflowRunStore(database))
                .ToArray();
            var projectTasks = projectStores.Select((candidate, index) => Task.Run(() =>
                candidate.AddReportGenerationArtifact(
                    project.ProjectId,
                    "race-report",
                    $"gen_project_{index}",
                    "report",
                    "text/plain",
                    "race.txt",
                    Encoding.UTF8.GetBytes($"project document {index}"),
                    CreatedAt.AddSeconds(index)))).ToArray();
            var projectResults = await Task.WhenAll(projectTasks);
            Assert.Equal(
                new[] { 1, 2 },
                projectResults.Select(result => result.Version).OrderBy(version => version).ToArray());
            Assert.Equal(2, seedStore.CountProjectArtifacts(project.ProjectId));
            var projectApi = new ArtifactApi(seedStore, new ProjectStore(database));
            foreach (var result in projectResults)
            {
                var content = projectApi.Content(project.ProjectId, "race-report", result.Version);
                Assert.NotNull(content);
                Assert.Equal(result.ByteLength, content!.Bytes.LongLength);
                Assert.Equal(
                    result.ContentHash,
                    Convert.ToHexString(SHA256.HashData(content.Bytes)).ToLowerInvariant());
            }
        }
        finally
        {
            Delete(root);
        }
    }

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-org-doc-{Guid.NewGuid():N}");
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
