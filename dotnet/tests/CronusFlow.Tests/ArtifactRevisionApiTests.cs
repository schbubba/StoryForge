using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CronusFlow.App.Web.Artifacts;
using CronusFlow.Conductor.Projects;
using CronusFlow.Conductor.Workflows;
using CronusFlow.Conductor.Workflows.Runs;
using CronusFlow.Core.Artifacts;
using CronusFlow.Core.Projects;
using CronusFlow.Core.Workflows;

namespace CronusFlow.Tests;

/// <summary>Revision requests make a linked version and their decisions move the active one.</summary>
public sealed class ArtifactRevisionApiTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Request_stores_a_linked_version_and_returns_it()
    {
        var root = RevisionFixture.TemporaryDirectory();
        try
        {
            var (store, projects, api, reviser, project) = Setup(root);
            RevisionFixture.Seed(store, project.ProjectId, "run_a", "outline", "{\"title\":\"A\"}");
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
            RevisionFixture.Delete(root);
        }
    }

    [Fact]
    public async Task Accept_activates_the_result_and_records_a_decision()
    {
        var root = RevisionFixture.TemporaryDirectory();
        try
        {
            var (store, _, api, _, project) = Setup(root);
            RevisionFixture.Seed(store, project.ProjectId, "run_a", "outline", "{\"title\":\"A\"}");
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
            RevisionFixture.Delete(root);
        }
    }

    [Fact]
    public async Task Reject_keeps_the_source_active()
    {
        var root = RevisionFixture.TemporaryDirectory();
        try
        {
            var (store, _, api, _, project) = Setup(root);
            RevisionFixture.Seed(store, project.ProjectId, "run_a", "outline", "{\"title\":\"A\"}");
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
            RevisionFixture.Delete(root);
        }
    }

    [Fact]
    public async Task Rollback_restores_the_version_that_was_active()
    {
        var root = RevisionFixture.TemporaryDirectory();
        try
        {
            var (store, _, api, _, project) = Setup(root);
            RevisionFixture.Seed(store, project.ProjectId, "run_a", "outline", "{\"title\":\"A\"}");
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
            RevisionFixture.Delete(root);
        }
    }

    [Fact]
    public async Task Rollback_restores_a_version_approved_by_a_decision()
    {
        var root = RevisionFixture.TemporaryDirectory();
        try
        {
            var (store, _, api, _, project) = Setup(root);
            RevisionFixture.Seed(store, project.ProjectId, "run_a", "outline", "{\"title\":\"A\"}");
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
            RevisionFixture.Delete(root);
        }
    }

    [Fact]
    public async Task Accept_does_not_use_an_already_active_result_as_its_rollback_version()
    {
        var root = RevisionFixture.TemporaryDirectory();
        try
        {
            var (store, _, api, _, project) = Setup(root);
            RevisionFixture.Seed(store, project.ProjectId, "run_a", "outline", "{\"title\":\"A\"}");
            var outline = WorkflowRunStore.FamilyId("artifact-test", "outline");
            store.RecordArtifactDecision(project.ProjectId, outline, 1, "approved", null, "tester");
            var revision = await RequestAsync(api, outline, 1, project.ProjectId, "Use B.");
            store.RecordArtifactDecision(project.ProjectId, outline, 2, "approved", null, "tester");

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
            RevisionFixture.Delete(root);
        }
    }

    [Fact]
    public async Task A_text_revision_is_accepted_and_rolled_back()
    {
        var root = RevisionFixture.TemporaryDirectory();
        try
        {
            var (store, projects, api, _, project) = Setup(root);
            RevisionFixture.Seed(
                store,
                project.ProjectId,
                "run_notes",
                "notes",
                "Once upon a time.",
                "text/plain");
            var notes = WorkflowRunStore.FamilyId("artifact-test", "notes");
            store.RecordArtifactDecision(
                project.ProjectId,
                notes,
                1,
                "approved",
                null,
                "tester");

            var revision = await RequestAsync(api, notes, 1, project.ProjectId, "Use B.");
            Assert.Equal(ArtifactRevisionStatuses.Requested, revision.Status);
            Assert.Equal(1, revision.SourceVersion);
            Assert.Equal(2, revision.ResultVersion);
            var accepted = api.Accept(
                revision.RevisionId,
                new ArtifactRevisionDecisionRequestDto("reviewer", null));

            Assert.NotNull(accepted);
            Assert.Equal(ArtifactRevisionStatuses.Accepted, accepted.Status);
            Assert.Equal(2, accepted.ActiveVersion);
            Assert.Equal(
                ArtifactStatus.Approved,
                store.GetProjectArtifact(project.ProjectId, notes, 2)!.Status);
            Assert.Equal(
                ArtifactStatus.Superseded,
                store.GetProjectArtifact(project.ProjectId, notes, 1)!.Status);
            Assert.Equal(
                "approved",
                store.GetArtifactDecision(project.ProjectId, notes, 2)!.Decision);
            var content = new ArtifactApi(store, projects)
                .Content(project.ProjectId, notes, 2);
            Assert.NotNull(content);
            Assert.Equal("text/plain", content.MediaType);
            Assert.EndsWith(".txt", content.FileName, StringComparison.Ordinal);
            Assert.Equal("{\"title\":\"B\"}", Encoding.UTF8.GetString(content.Bytes));

            var rolledBack = api.Rollback(
                revision.RevisionId,
                new ArtifactRevisionDecisionRequestDto("reviewer", null));

            Assert.NotNull(rolledBack);
            Assert.Equal(ArtifactRevisionStatuses.RolledBack, rolledBack.Status);
            Assert.Equal(1, rolledBack.ActiveVersion);
            Assert.Equal(
                ArtifactStatus.Approved,
                store.GetProjectArtifact(project.ProjectId, notes, 1)!.Status);
            Assert.Equal(
                ArtifactStatus.Superseded,
                store.GetProjectArtifact(project.ProjectId, notes, 2)!.Status);
            Assert.Equal(
                "rejected",
                store.GetArtifactDecision(project.ProjectId, notes, 2)!.Decision);
        }
        finally
        {
            RevisionFixture.Delete(root);
        }
    }

    [Fact]
    public async Task An_approval_from_before_the_active_table_still_rolls_back()
    {
        var root = RevisionFixture.TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            var (store, projects, _, _, project) = Setup(root);
            RevisionFixture.Seed(store, project.ProjectId, "run_a", "outline", "{\"title\":\"A\"}");
            var outline = WorkflowRunStore.FamilyId("artifact-test", "outline");
            store.RecordArtifactDecision(
                project.ProjectId,
                outline,
                1,
                "approved",
                null,
                "tester");

            // An old database has the decision but no active-version row.
            RevisionFixture.DeleteActiveRow(database, project.ProjectId, outline);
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
            RevisionFixture.Delete(root);
        }
    }

    [Fact]
    public async Task A_non_json_replacement_is_refused()
    {
        var root = RevisionFixture.TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Revisions", null);
            RevisionFixture.Seed(store, project.ProjectId, "run_a", "outline", "{\"title\":\"A\"}");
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
            RevisionFixture.Delete(root);
        }
    }

    [Fact]
    public async Task A_second_accept_and_a_rollback_with_no_earlier_version_conflict()
    {
        var root = RevisionFixture.TemporaryDirectory();
        try
        {
            var (store, _, api, _, project) = Setup(root);
            RevisionFixture.Seed(store, project.ProjectId, "run_a", "outline", "{\"title\":\"A\"}");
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
            RevisionFixture.Delete(root);
        }
    }

    [Fact]
    public async Task Unknown_artifacts_revisions_and_projects_read_as_null()
    {
        var root = RevisionFixture.TemporaryDirectory();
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
            RevisionFixture.Delete(root);
        }
    }

    [Fact]
    public async Task Requests_are_validated()
    {
        var root = RevisionFixture.TemporaryDirectory();
        try
        {
            var (store, _, api, _, project) = Setup(root);
            RevisionFixture.Seed(store, project.ProjectId, "run_a", "outline", "{\"title\":\"A\"}");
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
            RevisionFixture.Delete(root);
        }
    }

    [Fact]
    public async Task A_slow_runtime_times_out_and_a_failure_stores_nothing()
    {
        var root = RevisionFixture.TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Revisions", null);
            RevisionFixture.Seed(store, project.ProjectId, "run_a", "outline", "{\"title\":\"A\"}");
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
            RevisionFixture.Delete(root);
        }
    }

    [Fact]
    public async Task Revisions_are_listed_newest_first_for_one_project()
    {
        var root = RevisionFixture.TemporaryDirectory();
        try
        {
            var (store, projects, api, _, project) = Setup(root);
            var other = projects.Create("Other", null);
            RevisionFixture.Seed(store, project.ProjectId, "run_a", "outline", "{\"title\":\"A\"}");
            RevisionFixture.Seed(store, other.ProjectId, "run_b", "outline", "{\"title\":\"A\"}");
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
            RevisionFixture.Delete(root);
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
        Assert.Contains(
            "Rewrite the artifact",
            request.Configuration["instruction"],
            StringComparison.Ordinal);
        Assert.Contains(
            "Rewrite the artifact",
            request.Configuration["system"],
            StringComparison.Ordinal);
        Assert.Contains(
            "{{request.instruction}}",
            request.Configuration["template"],
            StringComparison.Ordinal);
        Assert.Contains(
            "{{context}}",
            request.Configuration["template"],
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "{{instruction}}",
            request.Configuration["template"],
            StringComparison.Ordinal);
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

        using var list = await client.GetAsync(
            $"/api/projects/{host.Project.ProjectId}/revisions");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        using var listBody = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        Assert.Equal(2, listBody.RootElement.GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task Host_times_out_a_hanging_runtime()
    {
        await using var host = await RevisionHost.StartAsync(TimeSpan.FromMilliseconds(250));
        host.Runtime.Mode = RevisionRuntimeMode.Hang;

        using var late = await host.Client.PostAsJsonAsync(
            $"/api/artifacts/{host.Outline}/versions/1/revisions?projectId={host.Project.ProjectId}",
            new { instruction = "Use D.", actor = "tester" });
        Assert.Equal(HttpStatusCode.GatewayTimeout, late.StatusCode);
        Assert.Null(host.Store.GetProjectArtifact(host.Project.ProjectId, host.Outline, 2));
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

    // An empty reply is refused for both artifact types, so the empty-text
    // rule must win over the JSON check. The JSON check refuses non-empty text.
    [Theory]
    [InlineData(false, RevisionRuntimeMode.TextReply, null, "no usable text")]
    [InlineData(false, RevisionRuntimeMode.TextReply, "", "no usable text")]
    [InlineData(
        false,
        RevisionRuntimeMode.TextReply,
        "   \n",
        "no usable text")]
    [InlineData(false, RevisionRuntimeMode.NoTextReply, null, "no usable text")]
    [InlineData(true, RevisionRuntimeMode.TextReply, null, "no usable text")]
    [InlineData(true, RevisionRuntimeMode.TextReply, "   \n", "no usable text")]
    [InlineData(
        true,
        RevisionRuntimeMode.TextReply,
        "Here is a new title.",
        "did not return valid JSON")]
    public async Task Host_refuses_a_reply_it_cannot_use(
        bool jsonArtifact,
        RevisionRuntimeMode mode,
        string? reply,
        string expectedMessage)
    {
        await using var host = await RevisionHost.StartAsync();
        // Only TextReply reads the reply; NoTextReply sends no text key.
        host.Runtime.ReplyText = mode == RevisionRuntimeMode.TextReply ? reply : null;
        host.Runtime.Mode = mode;

        await AssertRevisionRefused(
            host,
            jsonArtifact ? host.Outline : host.Notes,
            expectedMessage);
    }

    private static async Task AssertRevisionRefused(
        RevisionHost host,
        string artifactId,
        string expectedMessage)
    {
        const string EmptyText = "no usable text";
        const string InvalidJson = "did not return valid JSON";
        var unexpectedMessage = string.Equals(
                expectedMessage,
                EmptyText,
                StringComparison.Ordinal)
            ? InvalidJson
            : EmptyText;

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

}
