using StoryForge.App;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Drafts;
using StoryForge.Core.Episodes;
using StoryForge.Core.Jobs;
using StoryForge.Core.Qa;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class JobCommandTests
{
    private const string BriefJson =
        """{ "title": "The Quiet Part", "premise": "A dispatcher waits." }""";

    [Fact]
    public async Task Starts_statuses_lists_and_cancels_a_job()
    {
        var root = Path.Combine(Path.GetTempPath(), $"storyforge-jobs-{Guid.NewGuid():N}");
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var projects = new SqliteProjectStore(
                new ProjectStoreOptions { Directory = root }, clock);
            await projects.CreateAsync("demo", "Demo");
            var hierarchy = new ProjectHierarchyCommand(projects, clock);
            await hierarchy.CreateSeriesAsync(
                "demo", "series-1", "Series One", TextWriter.Null);
            await hierarchy.CreateSeasonAsync(
                "demo", "series-1", "season-1", "Season One", TextWriter.Null);
            await hierarchy.CreateEpisodeAsync(
                "demo", "episode-1", "Episode One", "series-1", "season-1", TextWriter.Null);

            var briefPath = Path.Combine(root, "brief.json");
            await File.WriteAllTextAsync(briefPath, BriefJson);
            var drafting = new DraftCommand(
                new FakeDraftingService(new EpisodeDraftEvent[]
                {
                    new EpisodeDraftCompleted(SampleData.Draft(BriefFile.Parse(BriefJson))),
                }),
                new FakePlanningService(),
                new DraftLinter(),
                new DraftStore(new DraftStoreOptions { Directory = root }, clock));
            var workspace = await new ProjectWorkspaceResolver(projects)
                .ResolveAsync("demo", "episode-1", forWriting: false);
            var command = new JobCommand(
                new ProjectWorkspaceResolver(projects),
                drafting,
                new QaTargetReader(new QaDeterministicChecker()),
                new QaReportStore(clock),
                clock);
            var output = new StringWriter();

            var exitCode = await command.StartAsync(
                "demo",
                "episode-1",
                briefPath,
                new InferenceTarget(),
                output,
                TextWriter.Null);

            Assert.Equal(0, exitCode);
            var text = output.ToString();
            Assert.Contains("job=job-", text, StringComparison.Ordinal);
            Assert.Contains("status=completed", text, StringComparison.Ordinal);
            Assert.Contains("stage=plan status=completed", text, StringComparison.Ordinal);
            Assert.Contains("qa=", text, StringComparison.Ordinal);

            var jobs = new JobStore(workspace.Project.Directory, clock);
            var job = Assert.Single(await jobs.ListAsync());
            Assert.Equal(JobStatus.Completed, job.Status);
            Assert.Equal("episode-1", job.EpisodeId);

            output = new StringWriter();
            Assert.Equal(0, await command.StatusAsync("demo", job.Id, output));
            Assert.Contains($"job={job.Id} status=completed", output.ToString(), StringComparison.Ordinal);

            output = new StringWriter();
            Assert.Equal(0, await command.ListAsync("demo", output));
            Assert.Contains($"job={job.Id}", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("episode=episode-1", output.ToString(), StringComparison.Ordinal);

            output = new StringWriter();
            Assert.Equal(0, await command.CancelAsync("demo", job.Id, output));
            Assert.Contains("status=completed", output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Resumes_a_failed_job_after_the_draft_stage()
    {
        var root = Path.Combine(Path.GetTempPath(), $"storyforge-jobs-{Guid.NewGuid():N}");
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var projects = new SqliteProjectStore(
                new ProjectStoreOptions { Directory = root }, clock);
            await projects.CreateAsync("demo", "Demo");
            var briefPath = Path.Combine(root, "brief.json");
            await File.WriteAllTextAsync(briefPath, BriefJson);
            var brief = BriefFile.Parse(BriefJson);
            var workspace = await new ProjectWorkspaceResolver(projects)
                .ResolveAsync("demo", null, forWriting: false);

            JobCommand NewCommand(FakeDraftingService drafting) => new(
                new ProjectWorkspaceResolver(projects),
                new DraftCommand(
                    drafting,
                    new FakePlanningService(),
                    new DraftLinter(),
                    new DraftStore(new DraftStoreOptions { Directory = root }, clock)),
                new QaTargetReader(new QaDeterministicChecker()),
                new QaReportStore(clock),
                clock);

            var failing = NewCommand(new FakeDraftingService(
                Array.Empty<EpisodeDraftEvent>(),
                draftFailure: new InvalidDataException("service stopped")));
            var output = new StringWriter();
            await Assert.ThrowsAsync<InvalidDataException>(() => failing.StartAsync(
                "demo",
                null,
                briefPath,
                new InferenceTarget(),
                output,
                TextWriter.Null));
            Assert.Contains("status=failed", output.ToString(), StringComparison.Ordinal);

            var jobs = new JobStore(workspace.Project.Directory, clock);
            var failed = Assert.Single(await jobs.ListAsync());
            Assert.Equal(JobStatus.Failed, failed.Status);
            Assert.Equal(JobStageStatus.Completed, failed.Stages[0].Status);

            var succeeding = NewCommand(new FakeDraftingService(new EpisodeDraftEvent[]
            {
                new EpisodeDraftCompleted(SampleData.Draft(brief)),
            }));
            output = new StringWriter();
            Assert.Equal(0, await succeeding.ResumeAsync(
                "demo", failed.Id, new InferenceTarget(), output, TextWriter.Null));
            Assert.Contains("status=completed", output.ToString(), StringComparison.Ordinal);
            Assert.Equal(JobStatus.Completed, (await jobs.ReadAsync(failed.Id)).Status);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Resume_completes_a_pending_sampled_review()
    {
        var root = Path.Combine(Path.GetTempPath(), $"storyforge-jobs-{Guid.NewGuid():N}");
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var projects = new SqliteProjectStore(
                new ProjectStoreOptions { Directory = root }, clock);
            await projects.CreateAsync("demo", "Demo");
            var briefPath = Path.Combine(root, "brief.json");
            await File.WriteAllTextAsync(briefPath, BriefJson);
            var brief = BriefFile.Parse(BriefJson);
            var targets = new QaTargetReader(new QaDeterministicChecker());
            var reports = new QaReportStore(clock);
            var drafting = new DraftCommand(
                new FakeDraftingService(new EpisodeDraftEvent[]
                {
                    new EpisodeDraftCompleted(SampleData.Draft(brief)),
                }),
                new FakePlanningService(),
                new DraftLinter(),
                new DraftStore(new DraftStoreOptions { Directory = root }, clock));
            var workspace = await new ProjectWorkspaceResolver(projects)
                .ResolveAsync("demo", null, forWriting: false);
            var jobs = new JobStore(workspace.Project.Directory, clock);
            var started = new JobCommand(
                new ProjectWorkspaceResolver(projects),
                drafting,
                targets,
                reports,
                clock);
            await started.StartAsync(
                "demo",
                null,
                briefPath,
                new InferenceTarget(),
                new StringWriter(),
                TextWriter.Null);
            var job = Assert.Single(await jobs.ListAsync());
            await jobs.UpdateAsync(job.Id, current => current with
            {
                QaSampleStatus = QaSampleStatus.Pending,
                QaSampleReason = "first:1",
            });

            var judge = new CountingJudge();
            var resumed = new JobCommand(
                new ProjectWorkspaceResolver(projects),
                drafting,
                targets,
                reports,
                clock,
                judge: judge);
            var output = new StringWriter();
            Assert.Equal(0, await resumed.ResumeAsync(
                "demo", job.Id, new InferenceTarget(), output, TextWriter.Null));

            Assert.Equal(1, judge.CallCount);
            Assert.Contains("qaSample=completed", output.ToString(), StringComparison.Ordinal);
            Assert.Equal(
                QaSampleStatus.Completed,
                (await jobs.ReadAsync(job.Id)).QaSampleStatus);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Resuming_after_a_failed_qa_reuses_the_completed_draft()
    {
        var root = Path.Combine(Path.GetTempPath(), $"storyforge-jobs-{Guid.NewGuid():N}");
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var projects = new SqliteProjectStore(
                new ProjectStoreOptions { Directory = root }, clock);
            await projects.CreateAsync("demo", "Demo");
            var briefPath = Path.Combine(root, "brief.json");
            await File.WriteAllTextAsync(briefPath, BriefJson);
            var brief = BriefFile.Parse(BriefJson);
            var planning = new FakePlanningService();
            var drafting = new FakeDraftingService(new EpisodeDraftEvent[]
            {
                new EpisodeDraftCompleted(SampleData.Draft(brief)),
            });
            var command = new JobCommand(
                new ProjectWorkspaceResolver(projects),
                new DraftCommand(
                    drafting,
                    planning,
                    new DraftLinter(),
                    new DraftStore(new DraftStoreOptions { Directory = root }, clock)),
                new QaTargetReader(new QaDeterministicChecker()),
                new QaReportStore(clock),
                clock);
            await command.StartAsync(
                "demo",
                null,
                briefPath,
                new InferenceTarget(),
                new StringWriter(),
                TextWriter.Null);

            var workspace = await new ProjectWorkspaceResolver(projects)
                .ResolveAsync("demo", null, forWriting: false);
            var jobs = new JobStore(workspace.Project.Directory, clock);
            var completed = Assert.Single(await jobs.ListAsync());
            var planCalls = planning.PlanCallCount;
            var draftCalls = drafting.DraftCallCount;
            var draftDirectory = completed.DraftDirectory;

            // The draft is durable; only QA is left incomplete.
            await jobs.UpdateAsync(completed.Id, current => current
                .SetStage(
                    new JobStage
                    {
                        Kind = JobStageKind.Qa,
                        Status = JobStageStatus.Failed,
                        StartedAt = SampleData.Now,
                        CompletedAt = SampleData.Now,
                        Error = "qa offline",
                    },
                    SampleData.Now)
                .SetStatus(JobStatus.Failed, SampleData.Now, "qa offline"));

            var output = new StringWriter();
            Assert.Equal(0, await command.ResumeAsync(
                "demo", completed.Id, new InferenceTarget(), output, TextWriter.Null));

            var resumed = await jobs.ReadAsync(completed.Id);
            Assert.Equal(JobStatus.Completed, resumed.Status);
            Assert.Equal(JobStageStatus.Completed, resumed.Stage(JobStageKind.Qa).Status);
            Assert.Equal(draftDirectory, resumed.DraftDirectory);
            Assert.Equal(planCalls, planning.PlanCallCount);
            Assert.Equal(draftCalls, drafting.DraftCallCount);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Refuses_a_second_runner_while_the_job_is_leased()
    {
        var root = Path.Combine(Path.GetTempPath(), $"storyforge-jobs-{Guid.NewGuid():N}");
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var projects = new SqliteProjectStore(
                new ProjectStoreOptions { Directory = root }, clock);
            await projects.CreateAsync("demo", "Demo");
            var briefPath = Path.Combine(root, "brief.json");
            await File.WriteAllTextAsync(briefPath, BriefJson);
            var brief = BriefFile.Parse(BriefJson);
            var workspace = await new ProjectWorkspaceResolver(projects)
                .ResolveAsync("demo", null, forWriting: false);

            JobCommand NewCommand(FakeDraftingService drafting) => new(
                new ProjectWorkspaceResolver(projects),
                new DraftCommand(
                    drafting,
                    new FakePlanningService(),
                    new DraftLinter(),
                    new DraftStore(new DraftStoreOptions { Directory = root }, clock)),
                new QaTargetReader(new QaDeterministicChecker()),
                new QaReportStore(clock),
                clock);

            await Assert.ThrowsAsync<InvalidDataException>(() => NewCommand(
                    new FakeDraftingService(
                        Array.Empty<EpisodeDraftEvent>(),
                        draftFailure: new InvalidDataException("service stopped")))
                .StartAsync(
                    "demo",
                    null,
                    briefPath,
                    new InferenceTarget(),
                    new StringWriter(),
                    TextWriter.Null));
            var jobs = new JobStore(workspace.Project.Directory, clock);
            var failed = Assert.Single(await jobs.ListAsync());

            using (jobs.AcquireExecutionLease(failed.Id))
            {
                var exception = await Assert.ThrowsAsync<JobAlreadyRunningException>(
                    () => NewCommand(new FakeDraftingService(new EpisodeDraftEvent[]
                        {
                            new EpisodeDraftCompleted(SampleData.Draft(brief)),
                        }))
                        .ResumeAsync(
                            "demo",
                            failed.Id,
                            new InferenceTarget(),
                            new StringWriter(),
                            TextWriter.Null));

                Assert.Contains("already running", exception.Message, StringComparison.Ordinal);
                Assert.Equal(JobStatus.Failed, (await jobs.ReadAsync(failed.Id)).Status);
            }

            // Once the owner releases the lease, the next resume runs.
            Assert.Equal(0, await NewCommand(new FakeDraftingService(new EpisodeDraftEvent[]
                {
                    new EpisodeDraftCompleted(SampleData.Draft(brief)),
                }))
                .ResumeAsync(
                    "demo",
                    failed.Id,
                    new InferenceTarget(),
                    new StringWriter(),
                    TextWriter.Null));
            Assert.Equal(JobStatus.Completed, (await jobs.ReadAsync(failed.Id)).Status);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Observes_a_cancellation_that_lands_while_the_job_is_being_claimed()
    {
        var root = Path.Combine(Path.GetTempPath(), $"storyforge-jobs-{Guid.NewGuid():N}");
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var projects = new SqliteProjectStore(
                new ProjectStoreOptions { Directory = root }, clock);
            await projects.CreateAsync("demo", "Demo");
            var briefPath = Path.Combine(root, "brief.json");
            await File.WriteAllTextAsync(briefPath, BriefJson);
            var brief = BriefFile.Parse(BriefJson);
            var workspace = await new ProjectWorkspaceResolver(projects)
                .ResolveAsync("demo", null, forWriting: false);
            var jobs = new JobStore(workspace.Project.Directory, clock);
            var created = await jobs.CreateAsync("demo", null, briefPath, BriefJson);

            // The runner read the job, then another process cancelled it before the
            // claim could land.
            var stale = await jobs.ReadAsync(created.Id);
            await jobs.RequestCancelAsync(created.Id);

            var planning = new FakePlanningService();
            var drafting = new FakeDraftingService(new EpisodeDraftEvent[]
            {
                new EpisodeDraftCompleted(SampleData.Draft(brief)),
            });
            var command = new JobCommand(
                new ProjectWorkspaceResolver(projects),
                new DraftCommand(
                    drafting,
                    planning,
                    new DraftLinter(),
                    new DraftStore(new DraftStoreOptions { Directory = root }, clock)),
                new QaTargetReader(new QaDeterministicChecker()),
                new QaReportStore(clock),
                clock);

            var result = await command.RunAsync(
                "demo", stale, new InferenceTarget(), TextWriter.Null);

            Assert.Equal(JobStatus.Cancelled, result.Status);
            Assert.Equal(JobStatus.Cancelled, (await jobs.ReadAsync(created.Id)).Status);
            Assert.Equal(0, planning.PlanCallCount);
            Assert.Equal(0, drafting.DraftCallCount);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Applies_a_cancellation_that_lands_while_a_running_job_is_claimed()
    {
        var root = Path.Combine(Path.GetTempPath(), $"storyforge-jobs-{Guid.NewGuid():N}");
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var projects = new SqliteProjectStore(
                new ProjectStoreOptions { Directory = root }, clock);
            await projects.CreateAsync("demo", "Demo");
            var briefPath = Path.Combine(root, "brief.json");
            await File.WriteAllTextAsync(briefPath, BriefJson);
            var brief = BriefFile.Parse(BriefJson);
            var workspace = await new ProjectWorkspaceResolver(projects)
                .ResolveAsync("demo", null, forWriting: false);
            var jobs = new JobStore(workspace.Project.Directory, clock);
            var created = await jobs.CreateAsync("demo", null, briefPath, BriefJson);
            await jobs.UpdateAsync(created.Id, current => current
                .SetStage(
                    new JobStage
                    {
                        Kind = JobStageKind.Plan,
                        Status = JobStageStatus.Running,
                        StartedAt = SampleData.Now,
                    },
                    SampleData.Now)
                .SetStatus(JobStatus.Running, SampleData.Now));

            // A run in another process read this snapshot, then the cancellation
            // arrived: the claim must end cancelled, not leave the job running.
            var stale = await jobs.ReadAsync(created.Id);
            await jobs.RequestCancelAsync(created.Id);

            var planning = new FakePlanningService();
            var drafting = new FakeDraftingService(new EpisodeDraftEvent[]
            {
                new EpisodeDraftCompleted(SampleData.Draft(brief)),
            });
            var command = new JobCommand(
                new ProjectWorkspaceResolver(projects),
                new DraftCommand(
                    drafting,
                    planning,
                    new DraftLinter(),
                    new DraftStore(new DraftStoreOptions { Directory = root }, clock)),
                new QaTargetReader(new QaDeterministicChecker()),
                new QaReportStore(clock),
                clock);

            var result = await command.RunAsync(
                "demo", stale, new InferenceTarget(), TextWriter.Null);

            Assert.Equal(JobStatus.Cancelled, result.Status);
            Assert.Equal(JobStatus.Cancelled, (await jobs.ReadAsync(created.Id)).Status);
            Assert.Equal(0, planning.PlanCallCount);
            Assert.Equal(0, drafting.DraftCallCount);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task The_cli_reports_a_job_that_another_process_is_running()
    {
        var root = Path.Combine(Path.GetTempPath(), $"storyforge-jobs-{Guid.NewGuid():N}");
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var projects = new SqliteProjectStore(
                new ProjectStoreOptions { Directory = root }, clock);
            var stored = await projects.CreateAsync("demo", "Demo");
            var briefPath = Path.Combine(root, "brief.json");
            await File.WriteAllTextAsync(briefPath, BriefJson);
            var jobs = new JobStore(stored.Directory, clock);
            var created = await jobs.CreateAsync("demo", null, briefPath, BriefJson);
            await jobs.UpdateAsync(created.Id, current =>
                current.SetStatus(JobStatus.Failed, SampleData.Now, "failed"));

            var output = new StringWriter();
            var error = new StringWriter();
            using (jobs.AcquireExecutionLease(created.Id))
            {
                var code = await Application.RunAsync(
                    new[]
                    {
                        "job", "resume", "--project", "demo", "--id", created.Id,
                        "--projects", root,
                    },
                    output,
                    error);

                Assert.Equal(3, code);
                Assert.Contains("already running", error.ToString(), StringComparison.Ordinal);
            }

            Assert.Equal(JobStatus.Failed, (await jobs.ReadAsync(created.Id)).Status);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private sealed class CountingJudge : IQaJudge
    {
        public int CallCount { get; private set; }

        public Task<QaJudgment> JudgeAsync(
            EpisodeBrief brief,
            string text,
            InferenceTarget? target = null,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(new QaJudgment
            {
                ProviderId = "mock",
                ModelId = "judge",
                RequestId = "req-1",
                PromptVersion = "qa-judge-v1",
                PromptHash = new string('a', 64),
                JudgedAt = SampleData.Now,
                Summary = "Looks coherent.",
                Dimensions = new[]
                {
                    QaJudgeDimension.Create("coherence", 4, "Clear cause and effect."),
                },
            });
        }
    }
}
