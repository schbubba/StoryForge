using StoryForge.App;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.ShortDrama.Drafts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Jobs;
using StoryForge.ShortDrama.Qa;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class BatchCommandTests
{
    private const string BriefJson =
        """{ "title": "The Quiet Part", "premise": "A dispatcher waits." }""";

    [Fact]
    public async Task Runs_a_manifest_and_caps_concurrency_to_provider_capacity()
    {
        var root = Path.Combine(Path.GetTempPath(), $"storyforge-batch-{Guid.NewGuid():N}");
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var projects = new SqliteProjectStore(
                new ProjectStoreOptions { Directory = root }, clock);
            await CreateProjectAsync(projects, clock);
            await WriteBriefsAsync(root, "episode-1", "episode-2");
            var manifestPath = Path.Combine(root, "batch.json");
            await File.WriteAllTextAsync(
                manifestPath,
                """
                {
                  "season": "season-1",
                  "briefs": [
                    { "episode": "episode-1", "brief": "briefs/episode-1.json" },
                    { "episode": "episode-2", "brief": "briefs/episode-2.json" }
                  ]
                }
                """);

            var command = NewCommand(projects, clock, capacity: 1);
            var output = new StringWriter();
            var exitCode = await command.StartAsync(
                "demo",
                manifestPath,
                requestedConcurrency: 4,
                QaSamplingPlan.None,
                new InferenceTarget(ProviderId: "local"),
                output,
                TextWriter.Null);

            Assert.Equal(0, exitCode);
            var text = output.ToString();
            Assert.Contains("concurrency=1 requested=4", text, StringComparison.Ordinal);
            Assert.Contains("completed=2 failed=0 cancelled=0", text, StringComparison.Ordinal);

            var workspace = await new ProjectWorkspaceResolver(projects)
                .ResolveAsync("demo", episodeId: null, forWriting: false);
            var jobs = await new JobStore(workspace.Project.Directory, clock).ListAsync();
            Assert.Equal(2, jobs.Count);
            Assert.All(jobs, job => Assert.Equal(JobStatus.Completed, job.Status));
            var batchId = Assert.Single(jobs.Select(job => job.BatchId).Distinct());

            output = new StringWriter();
            Assert.Equal(0, await command.StatusAsync("demo", batchId!, output));
            Assert.Contains("completed=2", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("episode=episode-1", output.ToString(), StringComparison.Ordinal);

            output = new StringWriter();
            Assert.Equal(0, await command.ListAsync("demo", output));
            Assert.Contains($"batch={batchId}", output.ToString(), StringComparison.Ordinal);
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
    public async Task Reports_a_missing_brief_without_stopping_other_episodes()
    {
        var root = Path.Combine(Path.GetTempPath(), $"storyforge-batch-{Guid.NewGuid():N}");
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var projects = new SqliteProjectStore(
                new ProjectStoreOptions { Directory = root }, clock);
            await CreateProjectAsync(projects, clock);
            await WriteBriefsAsync(root, "episode-1");
            var manifestPath = Path.Combine(root, "batch.json");
            await File.WriteAllTextAsync(
                manifestPath,
                """
                {
                  "briefs": [
                    { "episode": "episode-1", "brief": "briefs/episode-1.json" },
                    { "episode": "episode-2", "brief": "briefs/missing.json" }
                  ]
                }
                """);

            var command = NewCommand(projects, clock, capacity: null);
            var output = new StringWriter();
            var exitCode = await command.StartAsync(
                "demo",
                manifestPath,
                requestedConcurrency: 2,
                QaSamplingPlan.None,
                new InferenceTarget(),
                output,
                TextWriter.Null);

            Assert.Equal(3, exitCode);
            var text = output.ToString();
            Assert.Contains("episode=episode-2 job=- status=failed", text, StringComparison.Ordinal);
            Assert.Contains("completed=1 failed=1 cancelled=0", text, StringComparison.Ordinal);

            var workspace = await new ProjectWorkspaceResolver(projects)
                .ResolveAsync("demo", episodeId: null, forWriting: false);
            var job = Assert.Single(
                await new JobStore(workspace.Project.Directory, clock).ListAsync());
            Assert.Equal(JobStatus.Completed, job.Status);
            Assert.Equal("episode-1", job.EpisodeId);

            var batchId = job.BatchId!;
            var reports = new BatchReportStore(workspace.Project.Directory, clock);
            var report = await reports.ReadAsync(batchId);
            Assert.Equal(2, report.Items.Count);
            var missing = report.Item("episode-2");
            Assert.Equal(BatchItemStatus.Failed, missing.Status);
            Assert.Null(missing.JobId);
            Assert.Contains("FileNotFound", missing.Error, StringComparison.Ordinal);
            Assert.True(File.Exists(
                Path.Combine(reports.Directory, batchId, "batch.json")));

            output = new StringWriter();
            Assert.Equal(3, await command.StatusAsync("demo", batchId, output));
            Assert.Contains("episode=episode-2 job=- status=failed", output.ToString(),
                StringComparison.Ordinal);

            // Fix the missing input, then resume: the report retries preparation
            // and the new job runs to completion.
            await File.WriteAllTextAsync(
                Path.Combine(root, "briefs", "missing.json"), BriefJson);
            output = new StringWriter();
            var resumeExit = await command.ResumeAsync(
                "demo", batchId, new InferenceTarget(), output);
            Assert.True(resumeExit == 0, output.ToString());
            Assert.Contains("completed=2 failed=0", output.ToString(), StringComparison.Ordinal);

            var jobs = await new JobStore(workspace.Project.Directory, clock).ListAsync();
            Assert.Equal(2, jobs.Count);
            Assert.All(jobs, item => Assert.Equal(JobStatus.Completed, item.Status));
            var resumed = await reports.ReadAsync(batchId);
            Assert.All(resumed.Items, item => Assert.Equal(
                BatchItemStatus.Completed, item.Status));
            Assert.NotNull(resumed.Item("episode-2").JobId);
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
    public async Task Samples_the_first_n_and_records_why()
    {
        var root = Path.Combine(Path.GetTempPath(), $"storyforge-batch-{Guid.NewGuid():N}");
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var projects = new SqliteProjectStore(
                new ProjectStoreOptions { Directory = root }, clock);
            await CreateProjectAsync(projects, clock);
            await WriteBriefsAsync(root, "episode-1", "episode-2");
            var manifestPath = Path.Combine(root, "batch.json");
            await File.WriteAllTextAsync(
                manifestPath,
                """
                {
                  "briefs": [
                    { "episode": "episode-1", "brief": "briefs/episode-1.json" },
                    { "episode": "episode-2", "brief": "briefs/episode-2.json" }
                  ]
                }
                """);

            var judge = new FakeJudge();
            var command = NewCommand(projects, clock, capacity: null, judge);
            var output = new StringWriter();
            var exitCode = await command.StartAsync(
                "demo",
                manifestPath,
                requestedConcurrency: 2,
                QaSamplingPlan.First(1),
                new InferenceTarget(),
                output,
                TextWriter.Null);

            Assert.True(exitCode == 0, output.ToString());
            Assert.Contains(
                "sampled=1 unsampled=1 sampleFailed=0",
                output.ToString(),
                StringComparison.Ordinal);
            Assert.Contains("qaSampleReason=first:1", output.ToString(), StringComparison.Ordinal);
            Assert.Equal(1, judge.CallCount);

            var workspace = await new ProjectWorkspaceResolver(projects)
                .ResolveAsync("demo", episodeId: null, forWriting: false);
            var jobs = await new JobStore(workspace.Project.Directory, clock).ListAsync();
            var sampled = jobs.Single(job => job.EpisodeId == "episode-1");
            var unsampled = jobs.Single(job => job.EpisodeId == "episode-2");
            Assert.Equal(QaSampleStatus.Completed, sampled.QaSampleStatus);
            Assert.Equal(QaSampleStatus.NotSampled, unsampled.QaSampleStatus);
            Assert.NotNull(sampled.QaReportPath);
            Assert.NotNull(unsampled.QaReportPath);
            Assert.True(File.Exists(sampled.QaReportPath));
            Assert.True(File.Exists(unsampled.QaReportPath));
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
    public async Task A_failed_sampled_review_is_reported_separately()
    {
        var root = Path.Combine(Path.GetTempPath(), $"storyforge-batch-{Guid.NewGuid():N}");
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var projects = new SqliteProjectStore(
                new ProjectStoreOptions { Directory = root }, clock);
            await CreateProjectAsync(projects, clock);
            await WriteBriefsAsync(root, "episode-1");
            var manifestPath = Path.Combine(root, "batch.json");
            await File.WriteAllTextAsync(
                manifestPath,
                """
                {
                  "briefs": [
                    { "episode": "episode-1", "brief": "briefs/episode-1.json" }
                  ]
                }
                """);

            var command = NewCommand(
                projects, clock, capacity: null, new FailingJudge());
            var output = new StringWriter();
            var exitCode = await command.StartAsync(
                "demo",
                manifestPath,
                requestedConcurrency: 1,
                QaSamplingPlan.First(1),
                new InferenceTarget(),
                output,
                TextWriter.Null);

            Assert.Equal(3, exitCode);
            Assert.Contains("sampleFailed=1", output.ToString(), StringComparison.Ordinal);

            var workspace = await new ProjectWorkspaceResolver(projects)
                .ResolveAsync("demo", episodeId: null, forWriting: false);
            var job = Assert.Single(await new JobStore(workspace.Project.Directory, clock)
                .ListAsync());
            Assert.Equal(JobStatus.Completed, job.Status);
            Assert.Equal(QaSampleStatus.Failed, job.QaSampleStatus);
            Assert.Contains("judge unavailable", job.QaSampleError, StringComparison.Ordinal);
            Assert.NotNull(job.QaReportPath);
            Assert.True(File.Exists(job.QaReportPath));

            output = new StringWriter();
            Assert.Equal(3, await command.StatusAsync("demo", job.BatchId!, output));
            Assert.Contains("sampleFailed=1", output.ToString(), StringComparison.Ordinal);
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
    public async Task Resume_completes_a_failed_sampled_review_from_the_report()
    {
        var root = Path.Combine(Path.GetTempPath(), $"storyforge-batch-{Guid.NewGuid():N}");
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var projects = new SqliteProjectStore(
                new ProjectStoreOptions { Directory = root }, clock);
            await CreateProjectAsync(projects, clock);
            await WriteBriefsAsync(root, "episode-1");
            var manifestPath = Path.Combine(root, "batch.json");
            await File.WriteAllTextAsync(
                manifestPath,
                """
                {
                  "briefs": [
                    { "episode": "episode-1", "brief": "briefs/episode-1.json" }
                  ]
                }
                """);

            var starting = NewCommand(
                projects, clock, capacity: null, new FailingJudge());
            var output = new StringWriter();
            Assert.Equal(3, await starting.StartAsync(
                "demo",
                manifestPath,
                requestedConcurrency: 1,
                QaSamplingPlan.First(1),
                new InferenceTarget(),
                output,
                TextWriter.Null));

            var workspace = await new ProjectWorkspaceResolver(projects)
                .ResolveAsync("demo", episodeId: null, forWriting: false);
            var job = Assert.Single(await new JobStore(workspace.Project.Directory, clock)
                .ListAsync());
            var batchId = job.BatchId!;

            var judge = new FakeJudge();
            var resuming = NewCommand(projects, clock, capacity: null, judge);
            output = new StringWriter();
            var exitCode = await resuming.ResumeAsync(
                "demo", batchId, new InferenceTarget(), output);
            Assert.True(exitCode == 0, output.ToString());
            Assert.Contains("sampleFailed=0", output.ToString(), StringComparison.Ordinal);
            Assert.Equal(1, judge.CallCount);

            var report = await new BatchReportStore(workspace.Project.Directory, clock)
                .ReadAsync(batchId);
            var item = Assert.Single(report.Items);
            Assert.Equal(BatchItemStatus.Completed, item.Status);
            Assert.Equal(QaSampleStatus.Completed, item.QaSampleStatus);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static async Task CreateProjectAsync(
        SqliteProjectStore projects,
        TimeProvider clock)
    {
        await projects.CreateAsync("demo", "Demo");
        var hierarchy = new ProjectHierarchyCommand(projects, clock);
        await hierarchy.CreateSeriesAsync(
            "demo", "series-1", "Series One", TextWriter.Null);
        await hierarchy.CreateSeasonAsync(
            "demo", "series-1", "season-1", "Season One", TextWriter.Null);
        await hierarchy.CreateEpisodeAsync(
            "demo", "episode-1", "Episode One", "series-1", "season-1", TextWriter.Null);
        await hierarchy.CreateEpisodeAsync(
            "demo", "episode-2", "Episode Two", "series-1", "season-1", TextWriter.Null);
    }

    private static async Task WriteBriefsAsync(string root, params string[] episodes)
    {
        var directory = Path.Combine(root, "briefs");
        Directory.CreateDirectory(directory);
        foreach (var episode in episodes)
        {
            await File.WriteAllTextAsync(
                Path.Combine(directory, episode + ".json"),
                BriefJson);
        }
    }

    private static BatchCommand NewCommand(
        SqliteProjectStore projects,
        TimeProvider clock,
        int? capacity,
        IQaJudge? judge = null)
    {
        var brief = BriefFile.Parse(BriefJson);
        var targets = new QaTargetReader(new QaDeterministicChecker());
        var reports = new QaReportStore(clock);
        var jobCommand = new JobCommand(
            new ProjectWorkspaceResolver(projects),
            new DraftCommand(
                new FakeDraftingService(new EpisodeDraftEvent[]
                {
                    new EpisodeDraftCompleted(SampleData.Draft(brief)),
                }),
                new FakePlanningService(),
                new DraftLinter(),
                new DraftStore(new DraftStoreOptions { Directory = projects.Directory }, clock)),
            targets,
            reports,
            clock,
            judge: judge);
        return new BatchCommand(
            jobCommand,
            new QaCommand(targets, reports, judge),
            new ProjectWorkspaceResolver(projects),
            new FakeCapacity(capacity),
            new BatchScheduler(),
            clock);
    }

    private sealed class FailingJudge : IQaJudge
    {
        public Task<QaJudgment> JudgeAsync(
            EpisodeBrief brief,
            string text,
            InferenceTarget? target = null,
            CancellationToken cancellationToken = default) =>
            Task.FromException<QaJudgment>(
                new InvalidDataException("judge unavailable"));
    }

    private sealed class FakeJudge : IQaJudge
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

    private sealed class FakeCapacity : IProviderCapacityResolver
    {
        private readonly int? _capacity;

        public FakeCapacity(int? capacity)
        {
            _capacity = capacity;
        }

        public Task<int?> GetMaxConcurrencyAsync(
            InferenceTarget target,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(_capacity);
    }
}
