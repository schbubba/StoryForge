using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using StoryForge.App.Web;
using StoryForge.App.Web.Artifacts;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Artifacts;
using StoryForge.Core.Projects;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>Revision requests make a linked version and their decisions move the active one.</summary>
public sealed class ArtifactRevisionApiTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Request_stores_a_linked_version_and_returns_it()
    {
        var root = TemporaryDirectory();
        try
        {
            var (store, projects, api, reviser, project) = Setup(root);
            Seed(store, project.ProjectId, "run_a", "outline", "{\"title\":\"A\"}");
            var outline = WorkflowRunStore.FamilyId("artifact-test", "outline");

            var revision = await api.RequestAsync(
                outline,
                1,
                project.ProjectId,
                new ArtifactRevisionRequestDto("Make the title B.", "tester", "model-a"),
                CancellationToken.None);

            Assert.NotNull(revision);
            Assert.Equal(ArtifactRevisionStatuses.Requested, revision.Status);
            Assert.Equal(1, revision.SourceVersion);
            Assert.Equal(2, revision.ResultVersion);
            Assert.Equal("tester", revision.Actor);
            Assert.Equal("Make the title B.", revision.Instruction);
            Assert.Null(revision.ActiveVersion);

            var parent = Assert.Single(store.ArtifactParents(project.ProjectId, outline, 2));
            Assert.Equal(1, parent.ParentVersion);
            Assert.Equal(ArtifactEdgeRole.Primary, parent.Role);

            var content = new ArtifactApi(store, projects).Content(project.ProjectId, outline, 2);
            Assert.NotNull(content);
            Assert.Equal("application/json", content.MediaType);
            Assert.Equal("{\"title\":\"B\"}", Encoding.UTF8.GetString(content.Bytes));

            Assert.Equal("model-a", reviser.Model);
            Assert.Equal("Make the title B.", reviser.Instruction);
            Assert.Contains("\"title\"", reviser.Content, StringComparison.Ordinal);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Accept_activates_the_result_and_records_a_decision()
    {
        var root = TemporaryDirectory();
        try
        {
            var (store, _, api, _, project) = Setup(root);
            Seed(store, project.ProjectId, "run_a", "outline", "{\"title\":\"A\"}");
            var outline = WorkflowRunStore.FamilyId("artifact-test", "outline");
            var revision = await RequestAsync(api, outline, 1, project.ProjectId, "Use B.");

            var accepted = api.Accept(
                revision.RevisionId,
                new ArtifactRevisionDecisionRequestDto("reviewer", "Looks right."));

            Assert.NotNull(accepted);
            Assert.Equal(ArtifactRevisionStatuses.Accepted, accepted.Status);
            Assert.Equal(2, accepted.ActiveVersion);
            Assert.Equal("reviewer", accepted.DecidedBy);
            Assert.NotNull(accepted.DecidedAt);
            Assert.Equal(
                ArtifactStatus.Approved,
                store.GetProjectArtifact(project.ProjectId, outline, 2)!.Status);
            Assert.Equal(
                ArtifactStatus.Superseded,
                store.GetProjectArtifact(project.ProjectId, outline, 1)!.Status);
            var decision = store.GetArtifactDecision(project.ProjectId, outline, 2);
            Assert.NotNull(decision);
            Assert.Equal("approved", decision.Decision);
            Assert.Equal("Looks right.", decision.Comment);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Reject_keeps_the_source_active()
    {
        var root = TemporaryDirectory();
        try
        {
            var (store, _, api, _, project) = Setup(root);
            Seed(store, project.ProjectId, "run_a", "outline", "{\"title\":\"A\"}");
            var outline = WorkflowRunStore.FamilyId("artifact-test", "outline");
            store.RecordArtifactDecision(project.ProjectId, outline, 1, "approved", null, "tester");
            var revision = await RequestAsync(api, outline, 1, project.ProjectId, "Use B.");

            var rejected = api.Reject(
                revision.RevisionId,
                new ArtifactRevisionDecisionRequestDto("reviewer", null));

            Assert.NotNull(rejected);
            Assert.Equal(ArtifactRevisionStatuses.Rejected, rejected.Status);
            Assert.Equal(1, rejected.ActiveVersion);
            Assert.Equal(
                ArtifactStatus.Rejected,
                store.GetProjectArtifact(project.ProjectId, outline, 2)!.Status);
            Assert.Equal(
                "rejected",
                store.GetArtifactDecision(project.ProjectId, outline, 2)!.Decision);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Rollback_restores_the_version_that_was_active()
    {
        var root = TemporaryDirectory();
        try
        {
            var (store, _, api, _, project) = Setup(root);
            Seed(store, project.ProjectId, "run_a", "outline", "{\"title\":\"A\"}");
            var outline = WorkflowRunStore.FamilyId("artifact-test", "outline");
            var first = await RequestAsync(api, outline, 1, project.ProjectId, "Use B.");
            api.Accept(first.RevisionId, new ArtifactRevisionDecisionRequestDto("reviewer", null));
            var second = await RequestAsync(api, outline, 2, project.ProjectId, "Use C.");
            Assert.Equal(2, second.SourceVersion);

            var accepted = api.Accept(
                second.RevisionId,
                new ArtifactRevisionDecisionRequestDto("reviewer", null));
            Assert.Equal(3, accepted!.ActiveVersion);

            var rolledBack = api.Rollback(
                second.RevisionId,
                new ArtifactRevisionDecisionRequestDto("reviewer", null));

            Assert.NotNull(rolledBack);
            Assert.Equal(ArtifactRevisionStatuses.RolledBack, rolledBack.Status);
            Assert.Equal(2, rolledBack.ActiveVersion);
            Assert.Equal(
                ArtifactStatus.Superseded,
                store.GetProjectArtifact(project.ProjectId, outline, 3)!.Status);
            Assert.Equal(
                ArtifactStatus.Approved,
                store.GetProjectArtifact(project.ProjectId, outline, 2)!.Status);
            Assert.Equal(
                "rejected",
                store.GetArtifactDecision(project.ProjectId, outline, 3)!.Decision);
            var qa = new QaStore(Path.Combine(root, "runs.db"));
            var latest = Assert.Single(
                qa.ListLatestProjectArtifactsWithDecisions(project.ProjectId));
            Assert.Equal("rejected", latest.Decision!.Decision);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Rollback_restores_a_version_approved_by_a_decision()
    {
        var root = TemporaryDirectory();
        try
        {
            var (store, _, api, _, project) = Setup(root);
            Seed(store, project.ProjectId, "run_a", "outline", "{\"title\":\"A\"}");
            var outline = WorkflowRunStore.FamilyId("artifact-test", "outline");
            store.RecordArtifactDecision(project.ProjectId, outline, 1, "approved", null, "tester");
            var revision = await RequestAsync(api, outline, 1, project.ProjectId, "Use B.");

            var accepted = api.Accept(
                revision.RevisionId,
                new ArtifactRevisionDecisionRequestDto("reviewer", null));
            Assert.Equal(2, accepted!.ActiveVersion);

            var rolledBack = api.Rollback(
                revision.RevisionId,
                new ArtifactRevisionDecisionRequestDto("reviewer", null));

            Assert.NotNull(rolledBack);
            Assert.Equal(ArtifactRevisionStatuses.RolledBack, rolledBack.Status);
            Assert.Equal(1, rolledBack.ActiveVersion);
            Assert.Equal(
                ArtifactStatus.Approved,
                store.GetProjectArtifact(project.ProjectId, outline, 1)!.Status);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task An_approval_from_before_the_active_table_still_rolls_back()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            var (store, projects, _, _, project) = Setup(root);
            Seed(store, project.ProjectId, "run_a", "outline", "{\"title\":\"A\"}");
            var outline = WorkflowRunStore.FamilyId("artifact-test", "outline");
            store.RecordArtifactDecision(
                project.ProjectId,
                outline,
                1,
                "approved",
                null,
                "tester");

            // An old database has the decision but no active-version row.
            DeleteActiveRow(database, project.ProjectId, outline);
            Assert.Null(store.GetActiveArtifactVersion(project.ProjectId, outline));

            var reopened = new WorkflowRunStore(database);
            Assert.Equal(1, reopened.GetActiveArtifactVersion(project.ProjectId, outline));
            var api = new ArtifactRevisionApi(
                reopened,
                projects,
                new ArtifactApi(reopened, projects),
                new FakeReviser(),
                Timeout);
            var revision = await RequestAsync(api, outline, 1, project.ProjectId, "Use B.");

            api.Accept(revision.RevisionId, new ArtifactRevisionDecisionRequestDto("reviewer", null));
            var rolledBack = api.Rollback(
                revision.RevisionId,
                new ArtifactRevisionDecisionRequestDto("reviewer", null));

            Assert.NotNull(rolledBack);
            Assert.Equal(1, rolledBack.ActiveVersion);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task A_non_json_replacement_is_refused()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Revisions", null);
            Seed(store, project.ProjectId, "run_a", "outline", "{\"title\":\"A\"}");
            var outline = WorkflowRunStore.FamilyId("artifact-test", "outline");
            var api = new ArtifactRevisionApi(
                store,
                projects,
                new ArtifactApi(store, projects),
                new ProseReviser(),
                Timeout);

            await Assert.ThrowsAsync<ArtifactRevisionFailedException>(() => api.RequestAsync(
                outline,
                1,
                project.ProjectId,
                new ArtifactRevisionRequestDto("Use B.", "tester", null),
                CancellationToken.None));

            Assert.Empty(store.ListArtifactRevisions(project.ProjectId));
            Assert.Single(store.ListProjectArtifacts(project.ProjectId));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task A_second_accept_and_a_rollback_with_no_earlier_version_conflict()
    {
        var root = TemporaryDirectory();
        try
        {
            var (store, _, api, _, project) = Setup(root);
            Seed(store, project.ProjectId, "run_a", "outline", "{\"title\":\"A\"}");
            var outline = WorkflowRunStore.FamilyId("artifact-test", "outline");
            var revision = await RequestAsync(api, outline, 1, project.ProjectId, "Use B.");

            api.Accept(revision.RevisionId, new ArtifactRevisionDecisionRequestDto("reviewer", null));
            Assert.Throws<ArtifactReviewConflictException>(() => api.Accept(
                revision.RevisionId,
                new ArtifactRevisionDecisionRequestDto("reviewer", null)));
            Assert.Throws<ArtifactReviewConflictException>(() => api.Reject(
                revision.RevisionId,
                new ArtifactRevisionDecisionRequestDto("reviewer", null)));
            Assert.Throws<ArtifactReviewConflictException>(() => api.Rollback(
                revision.RevisionId,
                new ArtifactRevisionDecisionRequestDto("reviewer", null)));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Unknown_artifacts_revisions_and_projects_read_as_null()
    {
        var root = TemporaryDirectory();
        try
        {
            var (_, _, api, _, project) = Setup(root);

            Assert.Null(await api.RequestAsync(
                "missing:outline",
                1,
                project.ProjectId,
                new ArtifactRevisionRequestDto("Use B.", "tester", null),
                CancellationToken.None));
            Assert.Null(api.Accept(
                "qrev_missing",
                new ArtifactRevisionDecisionRequestDto("tester", null)));
            Assert.Null(api.Reject(
                "qrev_missing",
                new ArtifactRevisionDecisionRequestDto("tester", null)));
            Assert.Null(api.Rollback(
                "qrev_missing",
                new ArtifactRevisionDecisionRequestDto("tester", null)));
            Assert.Null(api.List("project_missing"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Requests_are_validated()
    {
        var root = TemporaryDirectory();
        try
        {
            var (store, _, api, _, project) = Setup(root);
            Seed(store, project.ProjectId, "run_a", "outline", "{\"title\":\"A\"}");
            var outline = WorkflowRunStore.FamilyId("artifact-test", "outline");

            await Assert.ThrowsAsync<ArgumentException>(() => api.RequestAsync(
                outline,
                1,
                project.ProjectId,
                new ArtifactRevisionRequestDto(" ", "tester", null),
                CancellationToken.None));
            await Assert.ThrowsAsync<ArgumentException>(() => api.RequestAsync(
                outline,
                1,
                project.ProjectId,
                new ArtifactRevisionRequestDto("Use B.", null, null),
                CancellationToken.None));
            Assert.Throws<ArgumentException>(() => api.Accept(
                "qrev_missing",
                new ArtifactRevisionDecisionRequestDto(null, null)));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task A_slow_runtime_times_out_and_a_failure_stores_nothing()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Revisions", null);
            Seed(store, project.ProjectId, "run_a", "outline", "{\"title\":\"A\"}");
            var outline = WorkflowRunStore.FamilyId("artifact-test", "outline");
            var artifacts = new ArtifactApi(store, projects);

            var slow = new ArtifactRevisionApi(
                store,
                projects,
                artifacts,
                new SlowReviser(),
                TimeSpan.FromMilliseconds(50));
            await Assert.ThrowsAsync<ArtifactRevisionTimeoutException>(() => slow.RequestAsync(
                outline,
                1,
                project.ProjectId,
                new ArtifactRevisionRequestDto("Use B.", "tester", null),
                CancellationToken.None));

            var broken = new ArtifactRevisionApi(
                store,
                projects,
                artifacts,
                new FailingReviser(),
                Timeout);
            await Assert.ThrowsAsync<ArtifactRevisionFailedException>(() => broken.RequestAsync(
                outline,
                1,
                project.ProjectId,
                new ArtifactRevisionRequestDto("Use B.", "tester", null),
                CancellationToken.None));

            Assert.Empty(store.ListArtifactRevisions(project.ProjectId));
            Assert.Single(store.ListProjectArtifacts(project.ProjectId));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Revisions_are_listed_newest_first_for_one_project()
    {
        var root = TemporaryDirectory();
        try
        {
            var (store, projects, api, _, project) = Setup(root);
            var other = projects.Create("Other", null);
            Seed(store, project.ProjectId, "run_a", "outline", "{\"title\":\"A\"}");
            Seed(store, other.ProjectId, "run_b", "outline", "{\"title\":\"A\"}");
            var outline = WorkflowRunStore.FamilyId("artifact-test", "outline");

            var first = await RequestAsync(api, outline, 1, project.ProjectId, "Use B.");
            WaitForClock();
            var second = await RequestAsync(api, outline, 1, project.ProjectId, "Use C.");
            Assert.True(second.CreatedAt > first.CreatedAt);

            var list = api.List(project.ProjectId);
            Assert.NotNull(list);
            Assert.Equal(2, list.Count);
            Assert.Equal(
                [second.RevisionId, first.RevisionId],
                list.Revisions.Select(revision => revision.RevisionId));
            Assert.Empty(api.List(other.ProjectId)!.Revisions);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task The_runtime_revision_asks_text_generate_and_reads_the_text()
    {
        var runtime = new CapturingStepRuntime();
        var reviser = new RuntimeArtifactReviser(runtime);

        var text = await reviser.ReviseAsync(
            "qrev_x",
            "artifact-test:outline",
            2,
            "application/json",
            "{\"title\":\"A\"}",
            "Use B.",
            "model-a",
            CancellationToken.None);

        Assert.Equal("{\"title\":\"B\"}", text);
        var request = runtime.Request;
        Assert.NotNull(request);
        Assert.Equal("qrev_x", request.RunId);
        Assert.Equal("text.generate", request.TypeId);
        Assert.Equal("json", request.Configuration["format"]);
        Assert.Equal("model-a", request.Model);
        Assert.Equal("text", request.OutputName);
        Assert.Equal(
            "Use B.",
            request.Inputs["request"]!["instruction"]!.GetValue<string>());
        Assert.Contains(
            "{\"title\":\"A\"}",
            request.Inputs["context"]!.GetValue<string>(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Host_covers_the_revision_request_variants()
    {
        await using var host = await RevisionHost.StartAsync();
        var client = host.Client;

        using var unknown = await client.PostAsJsonAsync(
            $"/api/artifacts/{host.Outline}/versions/99/revisions",
            new
            {
                instruction = "Use B.",
                actor = "tester",
                projectId = host.Project.ProjectId,
            });
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

        // The same family in two projects with no projectId is ambiguous.
        using var ambiguous = await client.PostAsJsonAsync(
            $"/api/artifacts/{host.Outline}/versions/1/revisions",
            new { instruction = "Use B.", actor = "tester" });
        Assert.Equal(HttpStatusCode.Conflict, ambiguous.StatusCode);

        host.Runtime.Mode = RevisionRuntimeMode.JsonReply;
        using var requested = await client.PostAsJsonAsync(
            $"/api/artifacts/{host.Outline}/versions/1/revisions?projectId={host.Project.ProjectId}",
            new { instruction = "Use B.", actor = "tester", model = "stub-model" });
        Assert.Equal(HttpStatusCode.OK, requested.StatusCode);
        using var requestedBody = JsonDocument.Parse(
            await requested.Content.ReadAsStringAsync());
        Assert.Equal(
            "requested",
            requestedBody.RootElement.GetProperty("status").GetString());
        Assert.Equal(
            2,
            requestedBody.RootElement.GetProperty("resultVersion").GetInt32());
        var result = host.Store.GetProjectArtifact(
            host.Project.ProjectId,
            host.Outline,
            2);
        Assert.NotNull(result);
        Assert.Equal("application/json", result.MediaType);

        host.Runtime.Mode = RevisionRuntimeMode.ProseReply;
        using var refused = await client.PostAsJsonAsync(
            $"/api/artifacts/{host.Outline}/versions/1/revisions?projectId={host.Project.ProjectId}",
            new { instruction = "Use C.", actor = "tester" });
        Assert.Equal(HttpStatusCode.BadGateway, refused.StatusCode);

        // A family that exists in one project resolves without projectId.
        host.Runtime.Mode = RevisionRuntimeMode.JsonReply;
        using var unique = await client.PostAsJsonAsync(
            $"/api/artifacts/{host.Script}/versions/1/revisions",
            new { instruction = "Use T.", actor = "tester" });
        Assert.Equal(HttpStatusCode.OK, unique.StatusCode);
        using var uniqueBody = JsonDocument.Parse(
            await unique.Content.ReadAsStringAsync());
        var uniqueId = uniqueBody.RootElement.GetProperty("revisionId").GetString();

        using var rejected = await client.PostAsJsonAsync(
            $"/api/revisions/{uniqueId}/reject",
            new { actor = "reviewer" });
        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
        using var rejectedBody = JsonDocument.Parse(
            await rejected.Content.ReadAsStringAsync());
        Assert.Equal(
            "rejected",
            rejectedBody.RootElement.GetProperty("status").GetString());
        Assert.Equal(
            1,
            rejectedBody.RootElement.GetProperty("activeVersion").GetInt32());

        host.Runtime.Mode = RevisionRuntimeMode.Hang;
        using var late = await client.PostAsJsonAsync(
            $"/api/artifacts/{host.Outline}/versions/1/revisions?projectId={host.Project.ProjectId}",
            new { instruction = "Use D.", actor = "tester" });
        Assert.Equal(HttpStatusCode.GatewayTimeout, late.StatusCode);

        using var list = await client.GetAsync(
            $"/api/projects/{host.Project.ProjectId}/revisions");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        using var listBody = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        Assert.Equal(2, listBody.RootElement.GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task Host_revises_a_text_artifact_and_skips_the_json_check()
    {
        await using var host = await RevisionHost.StartAsync();
        // A prose reply is not JSON, so only the text path can accept it.
        host.Runtime.Mode = RevisionRuntimeMode.ProseReply;

        using var response = await host.Client.PostAsJsonAsync(
            $"/api/artifacts/{host.Notes}/versions/1/revisions?projectId={host.Project.ProjectId}",
            new { instruction = "Use B.", actor = "tester" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());
        Assert.Equal(
            "requested",
            body.RootElement.GetProperty("status").GetString());
        Assert.Equal(
            2,
            body.RootElement.GetProperty("resultVersion").GetInt32());

        var result = host.Store.GetProjectArtifact(host.Project.ProjectId, host.Notes, 2);
        Assert.NotNull(result);
        Assert.Equal("text/plain", result.MediaType);
        Assert.EndsWith(".txt", result.RelativePath, StringComparison.Ordinal);

        var content = new ArtifactApi(host.Store, host.Projects)
            .Content(host.Project.ProjectId, host.Notes, 2);
        Assert.NotNull(content);
        Assert.Equal("text/plain", content.MediaType);
        Assert.Equal(
            "Here is a new title.",
            Encoding.UTF8.GetString(content.Bytes));

        // The runtime is asked for text, and it receives the source text.
        var request = host.Runtime.LastRequest;
        Assert.NotNull(request);
        Assert.Equal(
            "text",
            request["configuration"]!["format"]!.GetValue<string>());
        Assert.Contains(
            "Once upon a time.",
            request["inputs"]!["context"]!.GetValue<string>(),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n")]
    public async Task Host_refuses_a_reply_with_no_usable_text(string? reply)
    {
        await using var host = await RevisionHost.StartAsync();
        host.Runtime.Mode = RevisionRuntimeMode.TextReply;
        host.Runtime.ReplyText = reply;

        await AssertRevisionRefusedForNoUsableText(host, host.Notes);
    }

    [Fact]
    public async Task Host_refuses_a_reply_with_no_text_output()
    {
        await using var host = await RevisionHost.StartAsync();
        host.Runtime.Mode = RevisionRuntimeMode.NoTextReply;

        await AssertRevisionRefusedForNoUsableText(host, host.Notes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   \n")]
    public async Task Host_refuses_a_json_artifact_reply_with_no_usable_text(string? reply)
    {
        await using var host = await RevisionHost.StartAsync();
        host.Runtime.Mode = RevisionRuntimeMode.TextReply;
        host.Runtime.ReplyText = reply;

        // The empty-text rule must win over the JSON check for a JSON artifact.
        await AssertRevisionRefusedForNoUsableText(host, host.Outline);
    }

    [Fact]
    public async Task Host_refuses_a_json_artifact_reply_that_is_not_json()
    {
        await using var host = await RevisionHost.StartAsync();
        // Non-empty text, so only the JSON check can refuse it.
        host.Runtime.Mode = RevisionRuntimeMode.TextReply;
        host.Runtime.ReplyText = "Here is a new title.";

        await AssertRevisionRefused(
            host,
            host.Outline,
            "did not return valid JSON",
            "no usable text");
    }

    private static Task AssertRevisionRefusedForNoUsableText(
        RevisionHost host,
        string artifactId) =>
        AssertRevisionRefused(
            host,
            artifactId,
            "no usable text",
            "did not return valid JSON");

    private static async Task AssertRevisionRefused(
        RevisionHost host,
        string artifactId,
        string expectedMessage,
        string unexpectedMessage)
    {
        var artifactsDirectory = ProjectStorage.ArtifactsDirectory(
            host.Store.DatabasePath,
            host.Project.ProjectId);
        var filesBefore = Directory.GetFiles(artifactsDirectory).Length;

        using var response = await host.Client.PostAsJsonAsync(
            $"/api/artifacts/{artifactId}/versions/1/revisions?projectId={host.Project.ProjectId}",
            new { instruction = "Use B.", actor = "tester" });
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains(expectedMessage, body, StringComparison.Ordinal);
        Assert.DoesNotContain(unexpectedMessage, body, StringComparison.Ordinal);

        // A refused reply must store no row and no content file.
        Assert.Equal(filesBefore, Directory.GetFiles(artifactsDirectory).Length);
        Assert.Null(host.Store.GetProjectArtifact(host.Project.ProjectId, artifactId, 2));
        using var list = await host.Client.GetAsync(
            $"/api/projects/{host.Project.ProjectId}/revisions");
        using var listBody = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        Assert.Equal(0, listBody.RootElement.GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task A_revision_for_an_artifact_with_no_content_file_is_not_found()
    {
        await using var host = await RevisionHost.StartAsync();
        File.Delete(host.ContentPath(host.Outline, 1));
        Assert.Null(
            new ArtifactApi(host.Store, host.Projects)
                .Content(host.Project.ProjectId, host.Outline, 1));

        using var response = await host.Client.PostAsJsonAsync(
            $"/api/artifacts/{host.Outline}/versions/1/revisions?projectId={host.Project.ProjectId}",
            new { instruction = "Use B.", actor = "tester" });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("has no stored content", body, StringComparison.Ordinal);

        using var list = await host.Client.GetAsync(
            $"/api/projects/{host.Project.ProjectId}/revisions");
        using var listBody = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        Assert.Equal(0, listBody.RootElement.GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task A_revision_for_an_unreadable_content_file_is_a_server_error()
    {
        await using var host = await RevisionHost.StartAsync();
        // Hold the file open with no sharing, so the content read fails.
        using var locked = new FileStream(
            host.ContentPath(host.Outline, 1),
            FileMode.Open,
            FileAccess.Read,
            FileShare.None);

        using var response = await host.Client.PostAsJsonAsync(
            $"/api/artifacts/{host.Outline}/versions/1/revisions?projectId={host.Project.ProjectId}",
            new { instruction = "Use B.", actor = "tester" });
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("could not be read", body, StringComparison.Ordinal);

        using var list = await host.Client.GetAsync(
            $"/api/projects/{host.Project.ProjectId}/revisions");
        using var listBody = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        Assert.Equal(0, listBody.RootElement.GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task Host_serves_the_revision_routes()
    {
        await using var host = await RevisionHost.StartAsync();
        var client = host.Client;
        host.AddApproval(host.Outline);
        host.AddRevision("qrev_route", host.Outline, 1, "{\"title\":\"B\"}");

        using var list = await client.GetAsync(
            $"/api/projects/{host.Project.ProjectId}/revisions");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Contains(
            "qrev_route",
            await list.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);

        using var missing = await client.PostAsJsonAsync(
            "/api/artifacts/missing%3Aoutline/versions/1/revisions",
            new { instruction = "Use B.", actor = "tester" });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        using var accepted = await client.PostAsJsonAsync(
            "/api/revisions/qrev_route/accept",
            new { actor = "reviewer" });
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        using var acceptedBody = JsonDocument.Parse(
            await accepted.Content.ReadAsStringAsync());
        Assert.Equal(
            2,
            acceptedBody.RootElement.GetProperty("activeVersion").GetInt32());

        using var again = await client.PostAsJsonAsync(
            "/api/revisions/qrev_route/accept",
            new { actor = "reviewer" });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);

        using var rolled = await client.PostAsJsonAsync(
            "/api/revisions/qrev_route/rollback",
            new { actor = "reviewer" });
        Assert.Equal(HttpStatusCode.OK, rolled.StatusCode);

        using var unknown = await client.PostAsJsonAsync(
            "/api/revisions/qrev_missing/accept",
            new { actor = "reviewer" });
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    private static async Task<ArtifactRevisionDto> RequestAsync(
        ArtifactRevisionApi api,
        string artifactId,
        int version,
        string projectId,
        string instruction) =>
        await api.RequestAsync(
            artifactId,
            version,
            projectId,
            new ArtifactRevisionRequestDto(instruction, "tester", null),
            CancellationToken.None)
        ?? throw new InvalidOperationException("The revision was not stored.");

    private static (
        WorkflowRunStore Store,
        ProjectStore Projects,
        ArtifactRevisionApi Api,
        FakeReviser Reviser,
        ProjectRecord Project) Setup(string root)
    {
        var database = Path.Combine(root, "runs.db");
        var store = new WorkflowRunStore(database);
        var projects = new ProjectStore(database);
        var project = projects.Create("Revisions", null);
        var reviser = new FakeReviser();
        var api = new ArtifactRevisionApi(
            store,
            projects,
            new ArtifactApi(store, projects),
            reviser,
            Timeout);
        return (store, projects, api, reviser, project);
    }

    private static void Seed(
        WorkflowRunStore store,
        string projectId,
        string runId,
        string stepId,
        string content,
        string mediaType = "application/json")
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        var hash = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(bytes))
            .ToLowerInvariant();
        var extension = string.Equals(
                mediaType,
                "application/json",
                StringComparison.Ordinal)
            ? ".json"
            : ".txt";
        var directory = ProjectStorage.ArtifactsDirectory(store.DatabasePath, projectId);
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, hash + extension), bytes);

        store.CreateRun(
            runId,
            Package(),
            "{}",
            null,
            null,
            projectId,
            new string('a', 64),
            "package");
        store.Transition(runId, WorkflowRunStatuses.Succeeded, null, "run.succeeded");
        store.AddArtifact(new WorkflowArtifactRecord(
            runId,
            stepId,
            1,
            hash,
            mediaType,
            ProjectStorage.ArtifactRelativePath(projectId, hash + extension),
            bytes.LongLength,
            $"step:{stepId}#1",
            DateTimeOffset.UtcNow));
    }

    private static WorkflowPackage Package() => new(
        "package",
        "schema",
        "artifact-test",
        "Artifact test",
        "1.0.0",
        string.Empty,
        "1.0",
        [],
        [],
        [],
        [],
        new Dictionary<string, string>());

    private sealed class FakeReviser : IArtifactReviser
    {
        public string? Model { get; private set; }

        public string? Instruction { get; private set; }

        public string Content { get; private set; } = string.Empty;

        public Task<string?> ReviseAsync(
            string revisionId,
            string artifactId,
            int version,
            string mediaType,
            string content,
            string instruction,
            string? model,
            CancellationToken cancellationToken)
        {
            Model = model;
            Instruction = instruction;
            Content = content;
            return Task.FromResult<string?>("{\"title\":\"B\"}");
        }
    }

    private sealed class SlowReviser : IArtifactReviser
    {
        public async Task<string?> ReviseAsync(
            string revisionId,
            string artifactId,
            int version,
            string mediaType,
            string content,
            string instruction,
            string? model,
            CancellationToken cancellationToken)
        {
            await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            return "{}";
        }
    }

    /// <summary>
    /// One host for the revision route tests: a temporary data directory, two
    /// projects that share the outline family, one script family, a local step
    /// runtime and a running web server.
    /// </summary>
    private sealed class RevisionHost : IAsyncDisposable
    {
        private readonly string _root;
        private readonly WebServerHandle _server;
        private readonly RevisionRuntime _runtime;
        private readonly HttpClient _client;

        private RevisionHost(
            string root,
            WebServerHandle server,
            RevisionRuntime runtime,
            HttpClient client,
            WorkflowRunStore store,
            ProjectStore projects,
            ProjectRecord project)
        {
            _root = root;
            _server = server;
            _runtime = runtime;
            _client = client;
            Store = store;
            Projects = projects;
            Project = project;
        }

        public WorkflowRunStore Store { get; }

        public ProjectStore Projects { get; }

        public ProjectRecord Project { get; }

        public HttpClient Client => _client;

        public RevisionRuntime Runtime => _runtime;

        public string Outline => WorkflowRunStore.FamilyId("artifact-test", "outline");

        public string Script => WorkflowRunStore.FamilyId("artifact-test", "script");

        public string Notes => WorkflowRunStore.FamilyId("artifact-test", "notes");

        public static async Task<RevisionHost> StartAsync()
        {
            var root = TemporaryDirectory();
            RevisionRuntime? runtime = null;
            WebServerHandle? server = null;
            try
            {
                var database = Path.Combine(root, "runs.db");
                var store = new WorkflowRunStore(database);
                var projects = new ProjectStore(database);
                var project = projects.Create("Revisions", null);
                var other = projects.Create("Other", null);
                Seed(store, project.ProjectId, "run_a", "outline", "{\"title\":\"A\"}");
                Seed(store, other.ProjectId, "run_b", "outline", "{\"title\":\"A\"}");
                Seed(store, project.ProjectId, "run_script", "script", "{\"title\":\"S\"}");
                Seed(
                    store,
                    project.ProjectId,
                    "run_notes",
                    "notes",
                    "Once upon a time.",
                    "text/plain");
                store.RecordArtifactDecision(
                    project.ProjectId,
                    WorkflowRunStore.FamilyId("artifact-test", "script"),
                    1,
                    "approved",
                    null,
                    "tester");

                runtime = await RevisionRuntime.StartAsync();
                Directory.CreateDirectory(Path.Combine(root, "workflows"));
                server = await new WebCommand().StartAsync(
                    new WebCommandOptions
                    {
                        Port = 0,
                        WorkflowsDirectory = Path.Combine(root, "workflows"),
                        DataDirectory = root,
                        InferenceBaseAddress = runtime.BaseAddress,
                        InferenceTimeout = TimeSpan.FromSeconds(2),
                    });
                return new RevisionHost(
                    root,
                    server,
                    runtime,
                    server.CreateClient(),
                    store,
                    projects,
                    project);
            }
            catch
            {
                if (server is not null)
                {
                    await server.DisposeAsync();
                }

                if (runtime is not null)
                {
                    await runtime.DisposeAsync();
                }

                Delete(root);
                throw;
            }
        }

        public string ContentPath(string artifactId, int version)
        {
            var artifact = Store.GetProjectArtifact(Project.ProjectId, artifactId, version)
                ?? throw new InvalidOperationException("The artifact version was not seeded.");
            return Path.Combine(
                ProjectStorage.ArtifactsDirectory(Store.DatabasePath, Project.ProjectId),
                Path.GetFileName(artifact.RelativePath));
        }

        public void AddApproval(string artifactId) =>
            Store.RecordArtifactDecision(
                Project.ProjectId,
                artifactId,
                1,
                "approved",
                null,
                "tester");

        public void AddRevision(
            string revisionId,
            string artifactId,
            int version,
            string content)
        {
            var bytes = Encoding.UTF8.GetBytes(content);
            var hash = Convert.ToHexString(
                    System.Security.Cryptography.SHA256.HashData(bytes))
                .ToLowerInvariant();
            var relativePath = ProjectStorage.ArtifactRelativePath(
                Project.ProjectId,
                hash + ".json");
            var directory = ProjectStorage.ArtifactsDirectory(
                Store.DatabasePath,
                Project.ProjectId);
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(Path.Combine(directory, hash + ".json"), bytes);
            _ = Store.AddArtifactRevision(
                revisionId,
                Project.ProjectId,
                artifactId,
                version,
                "Use B.",
                "tester",
                "application/json",
                relativePath,
                bytes.LongLength,
                hash);
        }

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            await _server.DisposeAsync();
            await _runtime.DisposeAsync();
            Delete(_root);
        }
    }

    private enum RevisionRuntimeMode
    {
        JsonReply,
        ProseReply,
        TextReply,
        NoTextReply,
        Hang,
    }

    private sealed class RevisionRuntimeModeHolder
    {
        public RevisionRuntimeMode Mode { get; set; }

        public System.Text.Json.Nodes.JsonNode? LastRequest { get; set; }

        /// <summary>The text a <see cref="RevisionRuntimeMode.TextReply"/> sends back.</summary>
        public string? ReplyText { get; set; }
    }

    /// <summary>A local stand-in for the Python step runtime.</summary>
    private sealed class RevisionRuntime : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly RevisionRuntimeModeHolder _mode;

        private RevisionRuntime(
            WebApplication app,
            Uri baseAddress,
            RevisionRuntimeModeHolder mode)
        {
            _app = app;
            BaseAddress = baseAddress;
            _mode = mode;
        }

        public Uri BaseAddress { get; }

        public RevisionRuntimeMode Mode
        {
            get => _mode.Mode;
            set => _mode.Mode = value;
        }

        public System.Text.Json.Nodes.JsonNode? LastRequest => _mode.LastRequest;

        public string? ReplyText
        {
            get => _mode.ReplyText;
            set => _mode.ReplyText = value;
        }

        public static async Task<RevisionRuntime> StartAsync()
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            var mode = new RevisionRuntimeModeHolder();
            app.MapPost(
                "/v1/workflow/steps/execute",
                async (HttpContext context) =>
                {
                    using (var reader = new StreamReader(context.Request.Body))
                    {
                        mode.LastRequest = System.Text.Json.Nodes.JsonNode.Parse(
                            await reader.ReadToEndAsync());
                    }

                    switch (mode.Mode)
                    {
                        case RevisionRuntimeMode.Hang:
                            try
                            {
                                await Task.Delay(
                                    TimeSpan.FromSeconds(30),
                                    context.RequestAborted);
                            }
                            catch (OperationCanceledException)
                            {
                                return Results.Empty;
                            }

                            return Results.Json(new { status = "failed" });
                        case RevisionRuntimeMode.ProseReply:
                            return Results.Json(new
                            {
                                status = "succeeded",
                                outputs = new { text = "Here is a new title." },
                            });
                        case RevisionRuntimeMode.TextReply:
                            return Results.Json(new
                            {
                                status = "succeeded",
                                outputs = new { text = mode.ReplyText },
                            });
                        case RevisionRuntimeMode.NoTextReply:
                            return Results.Json(new
                            {
                                status = "succeeded",
                                outputs = new { },
                            });
                        default:
                            return Results.Json(new
                            {
                                status = "succeeded",
                                outputs = new { text = "{\"title\":\"B\"}" },
                            });
                    }
                });
            await app.StartAsync();
            return new RevisionRuntime(app, new Uri(app.Urls.First()), mode);
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    private sealed class CapturingStepRuntime : IWorkflowStepRuntime
    {
        public WorkflowStepRequest? Request { get; private set; }

        public Task<WorkflowStepResponse> ExecuteAsync(
            WorkflowStepRequest request,
            CancellationToken cancellationToken = default)
        {
            Request = request;
            return Task.FromResult(new WorkflowStepResponse(
                "succeeded",
                new Dictionary<string, System.Text.Json.Nodes.JsonNode?>(StringComparer.Ordinal)
                {
                    ["text"] = System.Text.Json.Nodes.JsonValue.Create("{\"title\":\"B\"}"),
                },
                [],
                Model: request.Model));
        }
    }

    private sealed class ProseReviser : IArtifactReviser
    {
        public Task<string?> ReviseAsync(
            string revisionId,
            string artifactId,
            int version,
            string mediaType,
            string content,
            string instruction,
            string? model,
            CancellationToken cancellationToken) =>
            Task.FromResult<string?>("Here is a new title for you.");
    }

    private sealed class FailingReviser : IArtifactReviser
    {
        public Task<string?> ReviseAsync(
            string revisionId,
            string artifactId,
            int version,
            string mediaType,
            string content,
            string instruction,
            string? model,
            CancellationToken cancellationToken) =>
            throw new ArtifactRevisionFailedException("The revision failed.");
    }

    private static void WaitForClock()
    {
        var before = DateTimeOffset.UtcNow;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (DateTimeOffset.UtcNow <= before)
        {
            Assert.True(
                clock.Elapsed < TimeSpan.FromSeconds(1),
                "The system clock did not advance.");
            Thread.Sleep(1);
        }
    }

    private static void DeleteActiveRow(string database, string projectId, string artifactId)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
            $"Data Source={database}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "DELETE FROM artifact_active_versions WHERE project_id = $project AND artifact_id = $artifact;";
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$artifact", artifactId);
        command.ExecuteNonQuery();
    }

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-revision-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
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
