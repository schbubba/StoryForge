using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>Runs pause for approval, survive a restart and keep their history.</summary>
public sealed class WorkflowRunServiceTests
{
    [Fact]
    public async Task A_run_pauses_for_approval_and_finishes_after_it()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new FakeRuntime();
            var service = new WorkflowRunService(store, Loader(), runtime);

            var runId = service.Start(package, Inputs(), projectId: "project_test");
            await service.ExecuteAsync(runId);

            var waiting = store.GetRun(runId)!;
            Assert.Equal(WorkflowRunStatuses.WaitingForApproval, waiting.Status);
            Assert.Equal("approve", store.GetPendingStepId(runId));
            var draft = store.GetStep(runId, "draft")!;
            Assert.Equal(WorkflowRunStatuses.Succeeded, draft.Status);
            Assert.Equal(1, runtime.Calls);

            var decided = service.Decide(runId, "approve", "approved", "tester", "Looks good.");
            Assert.Equal(WorkflowRunStatuses.Running, decided.Status);

            await service.ExecuteAsync(runId);

            var finished = store.GetRun(runId)!;
            Assert.Equal(WorkflowRunStatuses.Succeeded, finished.Status);
            Assert.Equal(1, runtime.Calls);
            var approval = store.GetApproval(runId, "approve")!;
            Assert.Equal("approved", approval.Decision);
            Assert.Equal("tester", approval.Actor);
            Assert.Equal("Looks good.", approval.Note);
            Assert.Contains(
                store.GetEvents(runId),
                item => item.Type == "run.waiting_for_approval");
            Assert.Contains(store.GetEvents(runId), item => item.Type == "run.succeeded");
            Assert.Null(store.GetPendingStepId(runId));
            Assert.Equal(
                ["draft", "approve"],
                store.GetSteps(runId)
                    .Where(step => step.Status == WorkflowRunStatuses.Succeeded)
                    .Select(step => step.StepId));
            Assert.True(store.TryAcquireLease(
                runId,
                "probe",
                DateTimeOffset.UtcNow.AddMinutes(1)));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task A_successful_step_keeps_replacement_notes()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new FakeRuntime(["font family 'Roboto' -> sans-serif"]);
            var service = new WorkflowRunService(store, Loader(), runtime);

            var runId = service.Start(package, Inputs(), projectId: "project_test");
            await service.ExecuteAsync(runId);

            var draft = store.GetStep(runId, "draft")!;
            Assert.Equal(WorkflowRunStatuses.Succeeded, draft.Status);
            Assert.NotNull(draft.DiagnosticsJson);
            using var diagnostics = JsonDocument.Parse(draft.DiagnosticsJson!);
            Assert.Contains("Roboto", diagnostics.RootElement[0].GetString());
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Artifact_write_failure_leaves_the_step_recoverable()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var data = Path.Combine(root, "data");
            var store = new WorkflowRunStore(Path.Combine(data, "runs.db"));
            var service = new WorkflowRunService(store, Loader(), new FakeRuntime());
            var runId = service.Start(package, Inputs(), projectId: "project_test");

            var bytes = Encoding.UTF8.GetBytes("{\"text\":\"The switchboard hummed.\"}");
            var artifactId = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            var artifactPath = Path.Combine(
                data,
                ProjectStorage.ArtifactRelativePath("project_test", artifactId + ".json")
                    .Replace('/', Path.DirectorySeparatorChar));
            var artifactsDirectory = Path.GetDirectoryName(artifactPath)!;
            Directory.CreateDirectory(artifactsDirectory);
            Directory.CreateDirectory(artifactPath);

            var failure = await Record.ExceptionAsync(() => service.ExecuteAsync(runId));

            Assert.True(
                failure is IOException or UnauthorizedAccessException,
                failure?.ToString());
            Assert.NotEqual(
                WorkflowRunStatuses.Succeeded,
                store.GetStep(runId, "draft")!.Status);
            Assert.Empty(store.ListArtifacts(runId));
            Assert.Empty(Directory.GetFiles(artifactsDirectory, "*.tmp"));

            Directory.Delete(artifactPath);
            await service.ExecuteAsync(runId);

            Assert.Equal(
                WorkflowRunStatuses.Succeeded,
                store.GetStep(runId, "draft")!.Status);
            var artifact = Assert.Single(store.ListArtifacts(runId));
            Assert.Equal("draft", artifact.StepId);
            Assert.Equal(bytes, File.ReadAllBytes(artifactPath));
            Assert.Empty(Directory.GetFiles(artifactsDirectory, "*.tmp"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Resume_repairs_a_succeeded_step_without_an_artifact()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var data = Path.Combine(root, "data");
            var store = new WorkflowRunStore(Path.Combine(data, "runs.db"));
            var service = new WorkflowRunService(store, Loader(), new FakeRuntime());
            var runId = service.Start(package, Inputs(), projectId: "project_test");
            await service.ExecuteAsync(runId);
            var artifact = Assert.Single(store.ListArtifacts(runId));
            var file = Path.Combine(
                data,
                artifact.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(file));

            using (var connection = new SqliteConnection($"Data Source={store.DatabasePath}"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    DELETE FROM run_artifacts
                    WHERE run_id = $run AND step_id = 'draft';
                    DELETE FROM project_artifacts
                    WHERE project_id = 'project_test' AND step_id = 'draft';
                    """;
                command.Parameters.AddWithValue("$run", runId);
                command.ExecuteNonQuery();
            }

            File.Delete(file);
            service.Decide(runId, "approve", "approved", "tester", null);
            await service.ExecuteAsync(runId);

            Assert.Equal(WorkflowRunStatuses.Succeeded, store.GetRun(runId)!.Status);
            var repaired = store.ListArtifacts(runId).Single(item => item.StepId == "draft");
            Assert.Equal(artifact.ArtifactId, repaired.ArtifactId);
            Assert.Equal(artifact.RelativePath, repaired.RelativePath);
            Assert.True(File.Exists(file));
            Assert.Equal(
                "The switchboard hummed.",
                JsonNode.Parse(File.ReadAllText(file))!["text"]!.GetValue<string>());
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Cancel_during_a_step_keeps_the_run_cancelled()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new BlockingRuntime();
            var service = new WorkflowRunService(store, Loader(), runtime);
            var runId = service.Start(package, Inputs(), projectId: "project_test");

            var execution = service.ExecuteAsync(runId);
            await runtime.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(service.Cancel(runId));
            runtime.Release.TrySetResult();
            await execution;

            Assert.Equal(WorkflowRunStatuses.Cancelled, store.GetRun(runId)!.Status);
            Assert.DoesNotContain(store.GetEvents(runId), item => item.Type == "run.succeeded");
            Assert.True(store.TryAcquireLease(
                runId,
                "probe",
                DateTimeOffset.UtcNow.AddMinutes(1)));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void A_run_cannot_start_in_an_archived_project()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var database = Path.Combine(root, "data", "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new StoryForge.Conductor.Projects.ProjectStore(database);
            var project = projects.Create("Archived", null);
            projects.SetStatus(
                project.ProjectId,
                StoryForge.Core.Projects.ProjectStatuses.Archived);
            var service = new WorkflowRunService(store, Loader(), new FakeRuntime());

            Assert.Throws<InvalidOperationException>(
                () => service.Start(package, Inputs(), projectId: project.ProjectId));
            Assert.Empty(store.ListRuns(500, 0, project.ProjectId));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task A_rejection_cancels_the_run()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var service = new WorkflowRunService(store, Loader(), new FakeRuntime());
            var runId = service.Start(package, Inputs(), projectId: "project_test");
            await service.ExecuteAsync(runId);

            Assert.Equal("project_test", store.GetRun(runId)!.ProjectId);
            Assert.Equal(
                WorkflowRunStatuses.WaitingForApproval,
                store.GetRun(runId)!.Status);
            Assert.Equal("approve", store.GetPendingStepId(runId));
            var pending = Assert.Single(store.ListPendingApprovals("project_test"));
            Assert.Equal("approve", pending.StepId);

            var decided = service.Decide(runId, "approve", "rejected", "tester", "Not yet.");

            Assert.Equal(WorkflowRunStatuses.Cancelled, decided.Status);
            Assert.Empty(store.ListPendingApprovals("project_test"));
            Assert.Equal("approval.rejected", decided.Error);
            await service.ExecuteAsync(runId);
            Assert.Equal(WorkflowRunStatuses.Cancelled, store.GetRun(runId)!.Status);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task A_change_request_reruns_the_revision_before_it_pauses_again()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadChangeRequestPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new FakeRuntime();
            var service = new WorkflowRunService(store, Loader(), runtime);
            var runId = service.Start(package, Inputs(), projectId: "project_test");
            await service.ExecuteAsync(runId);

            Assert.Equal(
                WorkflowRunStatuses.WaitingForApproval,
                store.GetRun(runId)!.Status);
            Assert.Equal(2, runtime.Calls);

            var decided = service.Decide(
                runId,
                "approve",
                "changes_requested",
                "tester",
                "Shorten the draft.");
            Assert.Equal(WorkflowRunStatuses.Running, decided.Status);
            await service.ExecuteAsync(runId);

            Assert.Equal(
                WorkflowRunStatuses.WaitingForApproval,
                store.GetRun(runId)!.Status);
            Assert.Equal("approve", store.GetPendingStepId(runId));
            Assert.Equal(
                2,
                Assert.Single(store.ListPendingApprovals("project_test")).Attempt);
            Assert.Equal(3, runtime.Calls);
            Assert.Equal(2, store.GetStep(runId, "revise")!.Attempt);
            Assert.Contains(
                store.GetEvents(runId),
                item => item.Type == "run.changes_requested");
            Assert.Contains(store.GetEvents(runId), item => item.Type == "step.superseded");

            service.Decide(runId, "approve", "approved", "tester", null);
            await service.ExecuteAsync(runId);

            Assert.Equal(WorkflowRunStatuses.Succeeded, store.GetRun(runId)!.Status);
            var approvals = store.GetApprovals(runId);
            Assert.Equal([1, 2], approvals.Select(approval => approval.Round));
            Assert.Equal(
                ["changes_requested", "approved"],
                approvals.Select(approval => approval.Decision));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task A_change_request_needs_a_note_and_a_revise_step()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var service = new WorkflowRunService(store, Loader(), new FakeRuntime());
            var runId = service.Start(package, Inputs(), projectId: "project_test");
            await service.ExecuteAsync(runId);

            Assert.Throws<ArgumentException>(
                () => service.Decide(runId, "approve", "changes_requested", "tester", null));
            Assert.Throws<InvalidOperationException>(
                () => service.Decide(
                    runId,
                    "approve",
                    "changes_requested",
                    "tester",
                    "Shorten it."));

            Assert.Equal(
                WorkflowRunStatuses.WaitingForApproval,
                store.GetRun(runId)!.Status);
            Assert.Null(store.GetApproval(runId, "approve"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task A_change_request_refuses_a_revise_step_it_does_not_depend_on()
    {
        var root = TemporaryDirectory();
        try
        {
            var missing = LoadChangeRequestPackage(root, "missing", "-missing");
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var service = new WorkflowRunService(store, Loader(), new FakeRuntime());
            var runId = service.Start(missing, Inputs(), projectId: "project_test");
            await service.ExecuteAsync(runId);

            Assert.Throws<InvalidOperationException>(
                () => service.Decide(
                    runId,
                    "approve",
                    "changes_requested",
                    "tester",
                    "Shorter."));

            var aside = LoadChangeRequestPackage(root, "approve", "-self");
            var second = service.Start(aside, Inputs(), projectId: "project_test");
            await service.ExecuteAsync(second);

            Assert.Throws<InvalidOperationException>(
                () => service.Decide(
                    second,
                    "approve",
                    "changes_requested",
                    "tester",
                    "Shorter."));
            Assert.Equal(
                WorkflowRunStatuses.WaitingForApproval,
                store.GetRun(second)!.Status);
            Assert.Null(store.GetApproval(second, "approve"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task A_change_request_reopens_an_earlier_approval_that_depends_on_the_revision()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadTwoGatePackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new FakeRuntime();
            var service = new WorkflowRunService(store, Loader(), runtime);
            var runId = service.Start(package, Inputs(), projectId: "project_test");
            await service.ExecuteAsync(runId);

            Assert.Equal("gate-one", store.GetPendingStepId(runId));
            service.Decide(runId, "gate-one", "approved", "tester", null);
            await service.ExecuteAsync(runId);

            Assert.Equal("gate-two", store.GetPendingStepId(runId));
            Assert.Equal(3, runtime.Calls);

            service.Decide(runId, "gate-two", "changes_requested", "tester", "Tighten it.");
            await service.ExecuteAsync(runId);

            Assert.Equal("gate-one", store.GetPendingStepId(runId));
            Assert.Equal(4, runtime.Calls);
            Assert.Equal(2, store.GetStep(runId, "revise")!.Attempt);
            Assert.Equal(
                WorkflowRunStatuses.Superseded,
                store.GetStep(runId, "gate-one")!.Status);
            var reopened = store.GetApprovals(runId)
                .Where(approval => approval.StepId == "gate-one")
                .ToArray();
            Assert.Equal([1, 2], reopened.Select(approval => approval.Round));
            Assert.Equal(
                ["approved", "changes_requested"],
                reopened.Select(approval => approval.Decision));
            Assert.Equal("system", reopened[1].Actor);

            service.Decide(runId, "gate-one", "approved", "tester", null);
            await service.ExecuteAsync(runId);
            Assert.Equal("gate-two", store.GetPendingStepId(runId));
            Assert.Equal(5, runtime.Calls);

            service.Decide(runId, "gate-two", "approved", "tester", null);
            await service.ExecuteAsync(runId);
            Assert.Equal(WorkflowRunStatuses.Succeeded, store.GetRun(runId)!.Status);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task A_paused_run_resumes_in_a_new_service_instance()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var database = Path.Combine(root, "data", "runs.db");
            var first = new WorkflowRunService(
                new WorkflowRunStore(database),
                Loader(),
                new FakeRuntime());
            var runId = first.Start(package, Inputs(), projectId: "project_test");
            await first.ExecuteAsync(runId);
            Assert.Equal(
                WorkflowRunStatuses.WaitingForApproval,
                new WorkflowRunStore(database).GetRun(runId)!.Status);

            var restarted = new WorkflowRunService(
                new WorkflowRunStore(database),
                Loader(),
                new FakeRuntime());
            restarted.Decide(runId, "approve", "approved", "tester", null);
            await restarted.ExecuteAsync(runId);

            Assert.Equal(
                WorkflowRunStatuses.Succeeded,
                new WorkflowRunStore(database).GetRun(runId)!.Status);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Resume_runs_a_queued_run()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var service = new WorkflowRunService(store, Loader(), new FakeRuntime());
            var runId = service.Start(package, Inputs(), projectId: "project_test");
            Assert.Equal(WorkflowRunStatuses.Queued, store.GetRun(runId)!.Status);

            await service.ResumeAsync();

            Assert.Equal(
                WorkflowRunStatuses.WaitingForApproval,
                store.GetRun(runId)!.Status);
            Assert.True(store.TryAcquireLease(
                runId,
                "probe",
                DateTimeOffset.UtcNow.AddMinutes(1)));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Resume_reaches_an_older_resumable_run_beyond_500_newer_runs()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new FakeRuntime();
            var service = new WorkflowRunService(store, Loader(), runtime);
            var olderQueued = service.Start(package, Inputs(), projectId: "project_test");
            var waiting = service.Start(package, Inputs(), projectId: "project_test");
            store.Transition(
                waiting,
                WorkflowRunStatuses.WaitingForApproval,
                null,
                "run.waiting_for_approval");

            var newer = Enumerable.Range(0, 501)
                .Select(index => new WorkflowRunSeed(
                    $"run_done_{index:000}",
                    package,
                    "{}",
                    null,
                    null,
                    "project_test",
                    null,
                    null,
                    null))
                .ToArray();
            store.CreateRuns(newer);
            using (var connection = new SqliteConnection(
                       $"Data Source={store.DatabasePath};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText =
                    "UPDATE runs SET status = $status WHERE run_id LIKE 'run_done_%';";
                command.Parameters.AddWithValue("$status", WorkflowRunStatuses.Succeeded);
                command.ExecuteNonQuery();
            }

            await service.ResumeAsync();

            Assert.Equal(1, runtime.Calls);
            Assert.Equal(
                WorkflowRunStatuses.WaitingForApproval,
                store.GetRun(olderQueued)!.Status);
            Assert.Equal(
                WorkflowRunStatuses.WaitingForApproval,
                store.GetRun(waiting)!.Status);
            Assert.Equal(
                WorkflowRunStatuses.Succeeded,
                store.GetRun("run_done_500")!.Status);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Lease_blocks_a_second_owner_and_expires()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            store.CreateRun("run_lease", package, "{}", null, null);
            var now = DateTimeOffset.UtcNow;

            Assert.True(store.TryAcquireLease(
                "run_lease",
                "host-a",
                now.AddMinutes(5),
                now));
            Assert.False(store.TryAcquireLease(
                "run_lease",
                "host-b",
                now.AddMinutes(5),
                now));
            Assert.True(store.RenewLease(
                "run_lease",
                "host-a",
                now.AddMinutes(10),
                now.AddMinutes(1)));
            Assert.False(store.RenewLease(
                "run_lease",
                "host-b",
                now.AddMinutes(10),
                now.AddMinutes(1)));
            Assert.True(store.TryAcquireLease(
                "run_lease",
                "host-b",
                now.AddMinutes(16),
                now.AddMinutes(11)));
            Assert.False(store.RenewLease(
                "run_lease",
                "host-a",
                now.AddMinutes(17),
                now.AddMinutes(12)));
            Assert.False(store.ReleaseLease("run_lease", "host-a"));
            Assert.True(store.ReleaseLease("run_lease", "host-b"));
            Assert.True(store.TryAcquireLease(
                "run_lease",
                "host-c",
                now.AddMinutes(17),
                now.AddMinutes(12)));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Renewal_keeps_the_lease_during_a_step_that_outlives_it()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var database = Path.Combine(root, "data", "runs.db");
            var store = new WorkflowRunStore(database);
            var blocking = new BlockingRuntime();
            var service = new WorkflowRunService(
                store,
                Loader(),
                blocking,
                leaseDuration: TimeSpan.FromSeconds(2),
                leaseHeartbeat: TimeSpan.FromMilliseconds(200));
            var runId = service.Start(package, Inputs(), projectId: "project_test");

            var running = service.ResumeAsync();
            await blocking.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // The step runs for more than two leases, so only the heartbeat can
            // keep the run owned.
            await Task.Delay(TimeSpan.FromSeconds(4));

            var secondStore = new WorkflowRunStore(database);
            Assert.False(secondStore.TryAcquireLease(
                runId,
                "second-host",
                DateTimeOffset.UtcNow.AddSeconds(2)));
            Assert.Equal(WorkflowRunStatuses.Running, store.GetRun(runId)!.Status);

            blocking.Release.TrySetResult();
            await running;

            Assert.Equal(1, blocking.Calls);
            Assert.Equal(
                WorkflowRunStatuses.WaitingForApproval,
                store.GetRun(runId)!.Status);
            Assert.Equal("approve", store.GetPendingStepId(runId));
            Assert.True(store.TryAcquireLease(
                runId,
                "probe",
                DateTimeOffset.UtcNow.AddMinutes(1)));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Renewal_survives_a_transient_store_error()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var database = Path.Combine(root, "data", "runs.db");
            var blocking = new BlockingRuntime();
            var store = new FlakyRenewalStore(
                database,
                () => blocking.Started.Task.IsCompleted);
            var service = new WorkflowRunService(
                store,
                Loader(),
                blocking,
                leaseDuration: TimeSpan.FromSeconds(2),
                leaseHeartbeat: TimeSpan.FromMilliseconds(200));
            var runId = service.Start(package, Inputs(), projectId: "project_test");

            var running = service.ResumeAsync();
            await blocking.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await WaitUntilAsync(
                () => store.FailedRenewals == 1,
                TimeSpan.FromSeconds(5));

            // The step is held past the lease. If the failed tick stopped the
            // timer, the lease would expire and a second host could take it.
            await Task.Delay(TimeSpan.FromSeconds(4));

            Assert.Equal(1, store.FailedRenewals);
            var secondStore = new WorkflowRunStore(database);
            Assert.False(secondStore.TryAcquireLease(
                runId,
                "second-host",
                DateTimeOffset.UtcNow.AddSeconds(2)));
            Assert.Equal(WorkflowRunStatuses.Running, store.GetRun(runId)!.Status);

            blocking.Release.TrySetResult();
            await running;

            Assert.Equal(1, blocking.Calls);
            Assert.Equal(
                WorkflowRunStatuses.WaitingForApproval,
                store.GetRun(runId)!.Status);
            Assert.True(store.TryAcquireLease(
                runId,
                "probe",
                DateTimeOffset.UtcNow.AddMinutes(1)));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Only_one_host_resumes_a_running_run_and_lease_loss_stops_the_old_owner()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var database = Path.Combine(root, "data", "runs.db");
            var ownerStore = new WorkflowRunStore(database);
            var blocking = new BlockingRuntime();
            var owner = new WorkflowRunService(ownerStore, Loader(), blocking);
            var runId = owner.Start(package, Inputs(), projectId: "project_test");

            var running = owner.ResumeAsync();
            await blocking.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var secondStore = new WorkflowRunStore(database);
            var secondRuntime = new FakeRuntime();
            var second = new WorkflowRunService(secondStore, Loader(), secondRuntime);
            await second.ResumeAsync();

            Assert.Equal(1, blocking.Calls);
            Assert.Equal(0, secondRuntime.Calls);
            Assert.Equal(WorkflowRunStatuses.Running, ownerStore.GetRun(runId)!.Status);
            Assert.Single(ownerStore.GetStepAttempts(runId));

            var takeover = DateTimeOffset.UtcNow.AddMinutes(20);
            Assert.True(ownerStore.TryAcquireLease(
                runId,
                "takeover",
                takeover.AddMinutes(5),
                takeover));
            blocking.Release.TrySetResult();
            await running;

            Assert.Equal(1, blocking.Calls);
            Assert.Equal(0, secondRuntime.Calls);
            Assert.Equal(WorkflowRunStatuses.Running, ownerStore.GetRun(runId)!.Status);
            var lostAttempt = Assert.Single(ownerStore.GetStepAttempts(runId));
            Assert.Equal(WorkflowRunStatuses.Cancelled, lostAttempt.Status);
            Assert.True(ownerStore.ReleaseLease(runId, "takeover"));

            await second.ResumeAsync();

            Assert.Equal(1, blocking.Calls);
            Assert.Equal(1, secondRuntime.Calls);
            Assert.Equal(
                WorkflowRunStatuses.WaitingForApproval,
                ownerStore.GetRun(runId)!.Status);
            Assert.Equal("approve", ownerStore.GetPendingStepId(runId));
            var attempts = ownerStore.GetStepAttempts(runId);
            Assert.Equal(2, attempts.Count);
            Assert.Single(attempts, step => step.Status == WorkflowRunStatuses.Succeeded);
            Assert.Single(attempts, step => step.Status == WorkflowRunStatuses.Cancelled);
            Assert.True(ownerStore.TryAcquireLease(
                runId,
                "probe",
                DateTimeOffset.UtcNow.AddMinutes(1)));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Resume_loop_retries_after_a_crashed_lease_expires()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new FakeRuntime();
            var service = new WorkflowRunService(store, Loader(), runtime);
            var runId = service.Start(package, Inputs(), projectId: "project_test");
            Assert.True(store.TryAcquireLease(
                runId,
                "crashed",
                DateTimeOffset.UtcNow.AddMilliseconds(500)));

            using var stop = new CancellationTokenSource();
            var loop = service.ResumeLoopAsync(
                TimeSpan.FromMilliseconds(50),
                stop.Token);
            await WaitUntilAsync(
                () => store.GetRun(runId)!.Status == WorkflowRunStatuses.WaitingForApproval,
                TimeSpan.FromSeconds(5));
            stop.Cancel();
            await loop;

            Assert.Equal(1, runtime.Calls);
            Assert.Equal("approve", store.GetPendingStepId(runId));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Stopping_the_resume_loop_does_not_cancel_a_running_step()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var blocking = new BlockingRuntime();
            var service = new WorkflowRunService(store, Loader(), blocking);
            var runId = service.Start(package, Inputs(), projectId: "project_test");

            using var stop = new CancellationTokenSource();
            var loop = service.ResumeLoopAsync(
                TimeSpan.FromMilliseconds(50),
                stop.Token);
            await blocking.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            stop.Cancel();
            blocking.Release.TrySetResult();
            await loop;

            Assert.Equal(
                WorkflowRunStatuses.WaitingForApproval,
                store.GetRun(runId)!.Status);
            Assert.Equal(1, blocking.Calls);
            Assert.DoesNotContain(store.GetEvents(runId), item => item.Type == "run.cancelled");
            Assert.True(store.TryAcquireLease(
                runId,
                "probe",
                DateTimeOffset.UtcNow.AddMinutes(1)));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Cancel_stops_a_waiting_run_and_refuses_a_second_decision()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var service = new WorkflowRunService(store, Loader(), new FakeRuntime());
            var runId = service.Start(package, Inputs(), projectId: "project_test");
            await service.ExecuteAsync(runId);

            service.Decide(runId, "approve", "approved", "tester", null);
            Assert.Throws<InvalidOperationException>(
                () => service.Decide(runId, "approve", "approved", "tester", null));

            Assert.True(service.Cancel(runId));
            Assert.False(service.Cancel(runId));
            Assert.Equal(WorkflowRunStatuses.Cancelled, store.GetRun(runId)!.Status);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task A_false_condition_skips_the_step_and_its_dependents()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadConditionalPackage(
                root,
                "draft.text != 'The switchboard hummed.'");
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new FakeRuntime();
            var service = new WorkflowRunService(store, Loader(), runtime);
            var runId = service.Start(package, Inputs(), projectId: "project_test");

            await service.ExecuteAsync(runId);

            Assert.Equal(
                WorkflowRunStatuses.WaitingForApproval,
                store.GetRun(runId)!.Status);
            Assert.Equal(1, runtime.Calls);

            var resumedStore = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var resumedRuntime = new FakeRuntime();
            var resumed = new WorkflowRunService(resumedStore, Loader(), resumedRuntime);
            resumed.Decide(runId, "approve", "approved", "tester", null);
            await resumed.ExecuteAsync(runId);

            Assert.Equal(
                WorkflowRunStatuses.WaitingForApproval,
                resumedStore.GetRun(runId)!.Status);
            Assert.Equal(
                WorkflowRunStatuses.Skipped,
                resumedStore.GetStep(runId, "optional")!.Status);
            resumed.Decide(runId, "final", "approved", "tester", null);
            await resumed.ExecuteAsync(runId);

            Assert.Equal(
                WorkflowRunStatuses.Succeeded,
                resumedStore.GetRun(runId)!.Status);
            Assert.Equal(0, resumedRuntime.Calls);
            Assert.Equal(
                WorkflowRunStatuses.Skipped,
                resumedStore.GetStep(runId, "revise")!.Status);
            Assert.Equal(
                WorkflowRunStatuses.Skipped,
                resumedStore.GetStep(runId, "finish")!.Status);
            Assert.Equal(
                WorkflowRunStatuses.Skipped,
                resumedStore.GetStep(runId, "review")!.Status);
            Assert.Null(resumedStore.GetStep(runId, "revise")!.StartedAt);
            var events = resumedStore.GetEvents(runId);
            Assert.Contains(events, item => item.Type == "step.skipped");
            Assert.DoesNotContain(
                events,
                item => item.Type == "step.started"
                    && item.PayloadJson.Contains("revise", StringComparison.Ordinal));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task A_true_condition_runs_the_step()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadConditionalPackage(
                root,
                "draft.text == 'The switchboard hummed.'");
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new FakeRuntime();
            var service = new WorkflowRunService(store, Loader(), runtime);
            var runId = service.Start(package, Inputs(), projectId: "project_test");

            await service.ExecuteAsync(runId);
            Assert.Equal(
                WorkflowRunStatuses.WaitingForApproval,
                store.GetRun(runId)!.Status);
            Assert.Equal(1, runtime.Calls);

            service.Decide(runId, "approve", "approved", "tester", null);
            await service.ExecuteAsync(runId);
            Assert.Equal(
                WorkflowRunStatuses.WaitingForApproval,
                store.GetRun(runId)!.Status);
            Assert.Equal(
                WorkflowRunStatuses.Skipped,
                store.GetStep(runId, "optional")!.Status);
            service.Decide(runId, "final", "approved", "tester", null);
            await service.ExecuteAsync(runId);

            Assert.Equal(WorkflowRunStatuses.Succeeded, store.GetRun(runId)!.Status);
            Assert.Equal(4, runtime.Calls);
            Assert.Equal(
                ["draft", "approve", "revise", "finish", "review", "final"],
                store.GetSteps(runId)
                    .Where(step => step.Status == WorkflowRunStatuses.Succeeded)
                    .Select(step => step.StepId));
        }
        finally
        {
            Delete(root);
        }
    }

    private static WorkflowPackageLoader Loader() =>
        new(WorkflowStepTypeCatalog.Platform);

    private static WorkflowPackage LoadConditionalPackage(string root, string condition)
    {
        var directory = Path.Combine(root, "condition-test");
        Directory.CreateDirectory(Path.Combine(directory, "models"));
        File.WriteAllText(
            Path.Combine(directory, "workflow.yaml"),
            """
            schema: storyforge.workflow/v2
            id: condition-test
            name: Condition test
            version: 1.0.0
            description: Generates text and skips a step on a condition.
            runtime:
              contract: storyforge.workflow-runtime/v1
            requirements:
              capabilities:
                - text-generation@1.0.0
                - approval@1.0.0
            inputs:
              - name: brief
                model: models/brief.yaml
                required: true
                description: The brief.
            models:
              - path: models/brief.yaml
              - path: models/text.yaml
              - path: models/review.yaml
              - path: models/decision.yaml
            steps:
              - id: draft
                uses: text.generate@1.0.0
                description: Draft the text.
                config:
                  instruction: Write one line.
                  template: "{{instruction}}"
                  format: text
                inputs:
                  - name: request
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: text
                    model: models/text.yaml
              - id: approve
                uses: human.approval@1.0.0
                description: Approve the draft.
                depends-on:
                  - draft
                config:
                  prompt: Approve the draft?
                inputs:
                  - name: subject
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: decision
                    model: models/decision.yaml
              - id: revise
                uses: text.generate@1.0.0
                description: Revise the draft.
                depends-on:
                  - draft
                when: __WHEN__
                config:
                  instruction: Revise one line.
                  template: "{{instruction}}"
                  format: text
                inputs:
                  - name: request
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: text
                    model: models/text.yaml
              - id: finish
                uses: text.generate@1.0.0
                description: Finish after the revision.
                depends-on:
                  - revise
                config:
                  instruction: Finish one line.
                  template: "{{instruction}}"
                  format: text
                inputs:
                  - name: request
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: text
                    model: models/text.yaml
              - id: review
                uses: text.review@1.0.0
                description: Review the revision.
                depends-on:
                  - revise
                config:
                  rubric: Check one line.
                  format: json
                  template: |
                    {{rubric}}
                    {{text}}
                inputs:
                  - name: text
                    model: models/text.yaml
                    from: revise.text
                outputs:
                  - name: result
                    model: models/review.yaml
              - id: optional
                uses: human.approval@1.0.0
                description: Optional approval.
                depends-on:
                  - approve
                  - draft
                when: "draft.text == 'never'"
                config:
                  prompt: Optional approval?
                inputs:
                  - name: subject
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: decision
                    model: models/decision.yaml
              - id: final
                uses: human.approval@1.0.0
                description: Final approval.
                depends-on:
                  - approve
                config:
                  prompt: Final approval?
                inputs:
                  - name: subject
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: decision
                    model: models/decision.yaml
            """
                .Replace("__WHEN__", condition, StringComparison.Ordinal));
        File.WriteAllText(
            Path.Combine(directory, "models", "brief.yaml"),
            """
            schema: storyforge.data-model/v1
            id: brief
            name: Brief
            version: 1.0.0
            kind: object
            description: A brief.
            fields:
              - name: title
                type: string
                required: true
                description: The title.
            """);
        File.WriteAllText(
            Path.Combine(directory, "models", "text.yaml"),
            """
            schema: storyforge.data-model/v1
            id: generated-text
            name: Generated text
            version: 1.0.0
            kind: text
            description: Generated text.
            """);
        File.WriteAllText(
            Path.Combine(directory, "models", "review.yaml"),
            """
            schema: storyforge.data-model/v1
            id: review
            name: Review
            version: 1.0.0
            kind: object
            description: One review.
            fields:
              - name: score
                type: integer
                required: true
                description: Score.
                constraints:
                  minimum: 1
                  maximum: 5
              - name: notes
                type: string
                required: true
                description: Notes.
            """);
        File.WriteAllText(
            Path.Combine(directory, "models", "decision.yaml"),
            """
            schema: storyforge.data-model/v1
            id: approval-decision
            name: Approval decision
            version: 1.0.0
            kind: object
            description: One decision.
            fields:
              - name: decision
                type: string
                required: true
                description: approved or rejected.
                constraints:
                  pattern: "^(approved|rejected)$"
              - name: actor
                type: string
                required: true
                description: Who decided.
              - name: note
                type: string
                required: false
                description: Why.
              - name: decidedAt
                type: string
                required: true
                description: When.
            """);

        var loaded = Loader().Load(directory);
        Assert.True(
            loaded.IsValid,
            string.Join(Environment.NewLine, loaded.Diagnostics.Select(item => item.Message)));
        return loaded.Package!;
    }

    private static WorkflowPackage LoadChangeRequestPackage(
        string root,
        string reviseStep = "revise",
        string suffix = "")
    {
        var directory = Path.Combine(root, $"change-request-test{suffix}");
        Directory.CreateDirectory(Path.Combine(directory, "models"));
        File.WriteAllText(
            Path.Combine(directory, "workflow.yaml"),
            """
            schema: storyforge.workflow/v2
            id: change-request-test
            name: Change request test
            version: 1.0.0
            description: Revises a draft and pauses for an approval that takes change requests.
            runtime:
              contract: storyforge.workflow-runtime/v1
            requirements:
              capabilities:
                - text-generation@1.0.0
                - approval@1.0.0
            inputs:
              - name: brief
                model: models/brief.yaml
                required: true
                description: The brief.
            models:
              - path: models/brief.yaml
              - path: models/text.yaml
              - path: models/decision.yaml
            steps:
              - id: draft
                uses: text.generate@1.0.0
                description: Draft the text.
                config:
                  instruction: Write one line.
                  template: "{{instruction}}"
                  format: text
                inputs:
                  - name: request
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: text
                    model: models/text.yaml
              - id: revise
                uses: text.generate@1.0.0
                description: Revise the draft.
                depends-on:
                  - draft
                config:
                  instruction: Revise one line.
                  template: "{{instruction}}"
                  format: text
                inputs:
                  - name: request
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: text
                    model: models/text.yaml
              - id: approve
                uses: human.approval@1.0.0
                description: Approve the revision.
                depends-on:
                  - revise
                config:
                  prompt: Approve the revision?
                  reviseStep: __REVISE__
                inputs:
                  - name: subject
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: decision
                    model: models/decision.yaml
            """.Replace("__REVISE__", reviseStep, StringComparison.Ordinal));
        WriteApprovalModels(directory);

        var loaded = Loader().Load(directory);
        Assert.True(
            loaded.IsValid,
            string.Join(Environment.NewLine, loaded.Diagnostics.Select(item => item.Message)));
        return loaded.Package!;
    }

    private static WorkflowPackage LoadTwoGatePackage(string root)
    {
        var directory = Path.Combine(root, "two-gate-test");
        Directory.CreateDirectory(Path.Combine(directory, "models"));
        File.WriteAllText(
            Path.Combine(directory, "workflow.yaml"),
            """
            schema: storyforge.workflow/v2
            id: two-gate-test
            name: Two gate test
            version: 1.0.0
            description: Two approvals, so a change request re-opens the first one.
            runtime:
              contract: storyforge.workflow-runtime/v1
            requirements:
              capabilities:
                - text-generation@1.0.0
                - approval@1.0.0
            inputs:
              - name: brief
                model: models/brief.yaml
                required: true
                description: The brief.
            models:
              - path: models/brief.yaml
              - path: models/text.yaml
              - path: models/decision.yaml
            steps:
              - id: draft
                uses: text.generate@1.0.0
                description: Draft the text.
                config:
                  instruction: Write one line.
                  template: "{{instruction}}"
                  format: text
                inputs:
                  - name: request
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: text
                    model: models/text.yaml
              - id: revise
                uses: text.generate@1.0.0
                description: Revise the draft.
                depends-on:
                  - draft
                config:
                  instruction: Revise one line.
                  template: "{{instruction}}"
                  format: text
                inputs:
                  - name: request
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: text
                    model: models/text.yaml
              - id: gate-one
                uses: human.approval@1.0.0
                description: Approve the revision.
                depends-on:
                  - revise
                config:
                  prompt: Approve the revision?
                  reviseStep: revise
                inputs:
                  - name: subject
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: decision
                    model: models/decision.yaml
              - id: polish
                uses: text.generate@1.0.0
                description: Polish the approved revision.
                depends-on:
                  - gate-one
                config:
                  instruction: Polish one line.
                  template: "{{instruction}}"
                  format: text
                inputs:
                  - name: request
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: text
                    model: models/text.yaml
              - id: gate-two
                uses: human.approval@1.0.0
                description: Approve the polished copy.
                depends-on:
                  - polish
                config:
                  prompt: Approve the polished copy?
                  reviseStep: revise
                inputs:
                  - name: subject
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: decision
                    model: models/decision.yaml
            """);
        WriteApprovalModels(directory);

        var loaded = Loader().Load(directory);
        Assert.True(
            loaded.IsValid,
            string.Join(Environment.NewLine, loaded.Diagnostics.Select(item => item.Message)));
        return loaded.Package!;
    }

    private static void WriteApprovalModels(string directory)
    {
        File.WriteAllText(
            Path.Combine(directory, "models", "brief.yaml"),
            """
            schema: storyforge.data-model/v1
            id: brief
            name: Brief
            version: 1.0.0
            kind: object
            description: A brief.
            fields:
              - name: title
                type: string
                required: true
                description: The title.
            """);
        File.WriteAllText(
            Path.Combine(directory, "models", "text.yaml"),
            """
            schema: storyforge.data-model/v1
            id: revised-text
            name: Revised text
            version: 1.0.0
            kind: text
            description: Revised text.
            """);
        File.WriteAllText(
            Path.Combine(directory, "models", "decision.yaml"),
            """
            schema: storyforge.data-model/v1
            id: approval-decision
            name: Approval decision
            version: 1.0.0
            kind: object
            description: One decision.
            fields:
              - name: decision
                type: string
                required: true
                description: approved or rejected.
                constraints:
                  pattern: "^(approved|rejected)$"
              - name: actor
                type: string
                required: true
                description: Who decided.
              - name: note
                type: string
                required: false
                description: Why.
              - name: decidedAt
                type: string
                required: true
                description: When.
            """);
    }

    private static WorkflowPackage LoadPackage(string root)
    {
        var directory = Path.Combine(root, "approval-test");
        Directory.CreateDirectory(Path.Combine(directory, "models"));
        File.WriteAllText(
            Path.Combine(directory, "workflow.yaml"),
            """
            schema: storyforge.workflow/v2
            id: approval-test
            name: Approval test
            version: 1.0.0
            description: Generates text and waits for one approval.
            runtime:
              contract: storyforge.workflow-runtime/v1
            requirements:
              capabilities:
                - text-generation@1.0.0
                - approval@1.0.0
            inputs:
              - name: brief
                model: models/brief.yaml
                required: true
                description: The brief.
            models:
              - path: models/brief.yaml
              - path: models/text.yaml
              - path: models/decision.yaml
            steps:
              - id: draft
                uses: text.generate@1.0.0
                description: Draft the text.
                config:
                  instruction: Write one line.
                  template: "{{instruction}}"
                  format: text
                inputs:
                  - name: request
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: text
                    model: models/text.yaml
              - id: approve
                uses: human.approval@1.0.0
                description: Approve the draft.
                depends-on:
                  - draft
                config:
                  prompt: Approve the draft?
                inputs:
                  - name: subject
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: decision
                    model: models/decision.yaml
            """);
        File.WriteAllText(
            Path.Combine(directory, "models", "brief.yaml"),
            """
            schema: storyforge.data-model/v1
            id: brief
            name: Brief
            version: 1.0.0
            kind: object
            description: A brief.
            fields:
              - name: title
                type: string
                required: true
                description: The title.
            """);
        File.WriteAllText(
            Path.Combine(directory, "models", "text.yaml"),
            """
            schema: storyforge.data-model/v1
            id: draft-text
            name: Draft text
            version: 1.0.0
            kind: text
            description: Draft text.
            """);
        File.WriteAllText(
            Path.Combine(directory, "models", "decision.yaml"),
            """
            schema: storyforge.data-model/v1
            id: approval-decision
            name: Approval decision
            version: 1.0.0
            kind: object
            description: One decision.
            fields:
              - name: decision
                type: string
                required: true
                description: approved or rejected.
                constraints:
                  pattern: "^(approved|rejected)$"
              - name: actor
                type: string
                required: true
                description: Who decided.
              - name: note
                type: string
                required: false
                description: Why.
              - name: decidedAt
                type: string
                required: true
                description: When.
            """);

        var loaded = Loader().Load(directory);
        Assert.True(loaded.IsValid, string.Join(Environment.NewLine, loaded.Diagnostics.Select(d => d.Message)));
        return loaded.Package!;
    }

    private static Dictionary<string, JsonNode?> Inputs() =>
        new(StringComparer.Ordinal)
        {
            ["brief"] = JsonNode.Parse("""{ "title": "The Quiet Part" }"""),
        };

    [Fact]
    public async Task Retry_step_reruns_only_the_failed_attempt()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new FailOnceRuntime();
            var service = new WorkflowRunService(store, Loader(), runtime);
            var runId = service.Start(package, Inputs(), projectId: "project_test");

            await service.ExecuteAsync(runId);

            Assert.Equal(WorkflowRunStatuses.Failed, store.GetRun(runId)!.Status);
            var failed = store.GetStep(runId, "draft")!;
            Assert.Equal(WorkflowRunStatuses.Failed, failed.Status);
            Assert.Equal(1, failed.Attempt);

            var retried = service.RetryStep(runId, "draft");
            Assert.Equal(WorkflowRunStatuses.Running, retried.Status);

            await service.ExecuteAsync(runId);

            Assert.Equal(
                WorkflowRunStatuses.WaitingForApproval,
                store.GetRun(runId)!.Status);
            var succeeded = store.GetStep(runId, "draft")!;
            Assert.Equal(WorkflowRunStatuses.Succeeded, succeeded.Status);
            Assert.Equal(2, succeeded.Attempt);
            Assert.Equal(2, store.GetStepAttempts(runId).Count);
            Assert.Equal(2, runtime.Calls);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Retry_run_requires_a_failure_before_the_first_step()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var service = new WorkflowRunService(store, Loader(), new FakeRuntime());
            var runId = service.Start(package, Inputs(), projectId: "project_test");
            store.Transition(
                runId,
                WorkflowRunStatuses.Failed,
                "before start",
                "run.failed");

            Assert.Equal(WorkflowRunStatuses.Running, service.RetryRun(runId).Status);
            Assert.Throws<InvalidOperationException>(() => service.RetryRun(runId));

            store.Transition(
                runId,
                WorkflowRunStatuses.Failed,
                "after a step",
                "run.failed");
            store.StartStep(runId, "draft", 1);
            store.FinishStep(
                runId,
                "draft",
                1,
                WorkflowRunStatuses.Failed,
                null,
                ["failed"],
                null,
                null,
                null);
            Assert.Throws<InvalidOperationException>(() => service.RetryRun(runId));
        }
        finally
        {
            Delete(root);
        }
    }

    [Theory]
    [InlineData(WorkflowRunStatuses.Queued)]
    [InlineData(WorkflowRunStatuses.Running)]
    [InlineData(WorkflowRunStatuses.WaitingForApproval)]
    [InlineData(WorkflowRunStatuses.Succeeded)]
    [InlineData(WorkflowRunStatuses.Cancelled)]
    public void Retry_run_refuses_every_state_but_failed(string status)
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var service = new WorkflowRunService(store, Loader(), new FakeRuntime());
            var runId = service.Start(package, Inputs(), projectId: "project_test");
            store.Transition(runId, status, null, "test.state");

            Assert.Throws<InvalidOperationException>(() => service.RetryRun(runId));
        }
        finally
        {
            Delete(root);
        }
    }

    [Theory]
    [InlineData(WorkflowRunStatuses.Queued)]
    [InlineData(WorkflowRunStatuses.Running)]
    [InlineData(WorkflowRunStatuses.WaitingForApproval)]
    [InlineData(WorkflowRunStatuses.Succeeded)]
    [InlineData(WorkflowRunStatuses.Cancelled)]
    public void Retry_step_refuses_every_state_but_failed(string status)
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var service = new WorkflowRunService(store, Loader(), new FakeRuntime());
            var runId = service.Start(package, Inputs(), projectId: "project_test");
            store.StartStep(runId, "draft", 1);
            store.FinishStep(
                runId,
                "draft",
                1,
                WorkflowRunStatuses.Failed,
                null,
                ["failed"],
                null,
                null,
                null);
            store.Transition(runId, status, null, "test.state");

            Assert.Throws<InvalidOperationException>(
                () => service.RetryStep(runId, "draft"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Retry_step_refuses_an_unknown_step_and_a_nonfailed_run()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var service = new WorkflowRunService(store, Loader(), new FailOnceRuntime());
            var runId = service.Start(package, Inputs(), projectId: "project_test");
            await service.ExecuteAsync(runId);

            Assert.Throws<KeyNotFoundException>(
                () => service.RetryStep(runId, "missing"));

            var second = service.Start(package, Inputs(), projectId: "project_test");
            await service.ExecuteAsync(second);
            await service.ExecuteAsync(second);
            Assert.Equal(
                WorkflowRunStatuses.WaitingForApproval,
                store.GetRun(second)!.Status);
            Assert.Throws<InvalidOperationException>(
                () => service.RetryStep(second, "draft"));
        }
        finally
        {
            Delete(root);
        }
    }

    private sealed class FailOnceRuntime : IWorkflowStepRuntime
    {
        public int Calls { get; private set; }

        public Task<WorkflowStepResponse> ExecuteAsync(
            WorkflowStepRequest request,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            if (Calls == 1)
            {
                return Task.FromResult(new WorkflowStepResponse(
                    WorkflowRunStatuses.Failed,
                    new Dictionary<string, JsonNode?>(StringComparer.Ordinal),
                    ["The first attempt failed."]));
            }

            return Task.FromResult(new WorkflowStepResponse(
                WorkflowRunStatuses.Succeeded,
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                {
                    [request.OutputName] = JsonValue.Create("The switchboard hummed."),
                },
                []));
        }
    }

    private sealed class FakeRuntime : IWorkflowStepRuntime
    {
        private readonly string[] _diagnostics;

        public FakeRuntime(string[]? diagnostics = null)
        {
            _diagnostics = diagnostics ?? [];
        }

        public int Calls { get; private set; }

        public Task<WorkflowStepResponse> ExecuteAsync(
            WorkflowStepRequest request,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new WorkflowStepResponse(
                "succeeded",
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                {
                    [request.OutputName] = request.TypeId == "text.review"
                        ? JsonNode.Parse("""{"score":3,"notes":"Good."}""")
                        : JsonValue.Create("The switchboard hummed."),
                },
                _diagnostics));
        }
    }

    private sealed class BlockingRuntime : IWorkflowStepRuntime
    {
        public int Calls { get; private set; }

        public TaskCompletionSource Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<WorkflowStepResponse> ExecuteAsync(
            WorkflowStepRequest request,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            Started.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return new WorkflowStepResponse(
                "succeeded",
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                {
                    [request.OutputName] = JsonValue.Create("The switchboard hummed."),
                },
                []);
        }
    }

    private sealed class FlakyRenewalStore : WorkflowRunStore
    {
        private readonly Func<bool> _shouldThrow;

        public FlakyRenewalStore(string databasePath, Func<bool> shouldThrow)
            : base(databasePath)
        {
            _shouldThrow = shouldThrow;
        }

        public int FailedRenewals { get; private set; }

        public override bool RenewLease(
            string runId,
            string ownerId,
            DateTimeOffset expiresAt,
            DateTimeOffset? utcNow = null)
        {
            if (FailedRenewals == 0 && _shouldThrow())
            {
                FailedRenewals++;
                throw new IOException("The run database is locked.");
            }

            return base.RenewLease(runId, ownerId, expiresAt, utcNow);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow.Add(timeout);
        while (!condition())
        {
            if (DateTimeOffset.UtcNow >= deadline)
            {
                throw new TimeoutException("The condition did not become true.");
            }

            await Task.Delay(25);
        }
    }

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-run-service-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
