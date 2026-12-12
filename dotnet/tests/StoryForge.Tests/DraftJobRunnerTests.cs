using StoryForge.App;
using StoryForge.App.Storage;
using StoryForge.ShortDrama.Drafts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Jobs;
using StoryForge.ShortDrama.Qa;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class DraftJobRunnerTests
{
    private const string BriefJson =
        """{ "title": "The Quiet Part", "premise": "A dispatcher waits." }""";

    [Fact]
    public async Task Completes_plan_draft_and_deterministic_qa()
    {
        var root = NewRoot();
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var drafts = new DraftStore(new DraftStoreOptions
            {
                Directory = Path.Combine(root, "drafts"),
            }, clock);
            var jobs = new JobStore(root, clock);
            var planning = new FakePlanningService();
            var drafting = new FakeDraftingService(new EpisodeDraftEvent[]
            {
                new EpisodeDraftCompleted(SampleData.Draft(BriefFile.Parse(BriefJson))),
            });
            var runner = NewRunner(drafts, jobs, planning, drafting, clock);
            var job = await jobs.CreateAsync("demo", null, Path.Combine(root, "brief.json"), BriefJson);

            var completed = await runner.RunAsync(
                job,
                drafts,
                DraftRecordScope.Flat,
                artifacts: null,
                context: null,
                new InferenceTarget(),
                TextWriter.Null);

            Assert.Equal(JobStatus.Completed, completed.Status);
            Assert.All(completed.Stages, stage =>
                Assert.Equal(JobStageStatus.Completed, stage.Status));
            Assert.NotNull(completed.PlanDirectory);
            Assert.NotNull(completed.RecordId);
            Assert.NotNull(completed.QaReportPath);
            Assert.True(File.Exists(completed.QaReportPath));
            Assert.Equal(1, planning.PlanCallCount);
            Assert.Equal(1, drafting.DraftCallCount);

            var reloaded = await jobs.ReadAsync(job.Id);
            Assert.Equal(JobStatus.Completed, reloaded.Status);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Resume_skips_a_completed_plan_stage()
    {
        var root = NewRoot();
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var drafts = new DraftStore(new DraftStoreOptions
            {
                Directory = Path.Combine(root, "drafts"),
            }, clock);
            var jobs = new JobStore(root, clock);
            var planning = new FakePlanningService();
            var failingDrafting = new FakeDraftingService(
                Array.Empty<EpisodeDraftEvent>(),
                draftFailure: new InvalidDataException("service stopped"));
            var job = await jobs.CreateAsync("demo", null, Path.Combine(root, "brief.json"), BriefJson);

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                NewRunner(drafts, jobs, planning, failingDrafting, clock).RunAsync(
                    job,
                    drafts,
                    DraftRecordScope.Flat,
                    artifacts: null,
                    context: null,
                    new InferenceTarget(),
                    TextWriter.Null));

            var failed = await jobs.ReadAsync(job.Id);
            Assert.Equal(JobStatus.Failed, failed.Status);
            Assert.Equal(JobStageStatus.Completed, failed.Stage(JobStageKind.Plan).Status);
            Assert.Equal(JobStageStatus.Failed, failed.Stage(JobStageKind.Draft).Status);
            Assert.Equal(1, planning.PlanCallCount);

            var successfulDrafting = new FakeDraftingService(new EpisodeDraftEvent[]
            {
                new EpisodeDraftCompleted(SampleData.Draft(BriefFile.Parse(BriefJson))),
            });
            var completed = await NewRunner(
                    drafts,
                    jobs,
                    planning,
                    successfulDrafting,
                    clock)
                .RunAsync(
                    failed,
                    drafts,
                    DraftRecordScope.Flat,
                    artifacts: null,
                    context: null,
                    new InferenceTarget(),
                    TextWriter.Null);

            Assert.Equal(JobStatus.Completed, completed.Status);
            Assert.Equal(1, planning.PlanCallCount);
            Assert.Equal(1, successfulDrafting.DraftCallCount);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Does_not_restart_a_cancelled_job()
    {
        var root = NewRoot();
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var drafts = new DraftStore(new DraftStoreOptions
            {
                Directory = Path.Combine(root, "drafts"),
            }, clock);
            var jobs = new JobStore(root, clock);
            var planning = new FakePlanningService();
            var drafting = new FakeDraftingService(Array.Empty<EpisodeDraftEvent>());
            var job = await jobs.CreateAsync("demo", null, Path.Combine(root, "brief.json"), BriefJson);
            var cancelled = await jobs.RequestCancelAsync(job.Id);

            var result = await NewRunner(drafts, jobs, planning, drafting, clock)
                .RunAsync(
                    cancelled,
                    drafts,
                    DraftRecordScope.Flat,
                    artifacts: null,
                    context: null,
                    new InferenceTarget(),
                    TextWriter.Null);

            Assert.Equal(JobStatus.Cancelled, result.Status);
            Assert.Equal(0, planning.PlanCallCount);
            Assert.Equal(0, drafting.DraftCallCount);
        }
        finally
        {
            Delete(root);
        }
    }

    private static DraftJobRunner NewRunner(
        DraftStore drafts,
        JobStore jobs,
        FakePlanningService planning,
        FakeDraftingService drafting,
        TimeProvider clock) =>
        new(
            new DraftCommand(drafting, planning, new DraftLinter(), drafts),
            jobs,
            new QaTargetReader(new QaDeterministicChecker()),
            new QaReportStore(clock),
            clock);

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-job-runner-{Guid.NewGuid():N}");

    private static void Delete(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
