using StoryForge.App.Storage;
using StoryForge.ShortDrama.Jobs;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class JobStoreTests
{
    [Fact]
    public async Task Creates_lists_and_reads_a_job()
    {
        var root = NewRoot();
        try
        {
            var store = new JobStore(root, new FixedTimeProvider(SampleData.Now));
            var job = await store.CreateAsync(
                "demo",
                "episode-1",
                Path.Combine(root, "brief.json"),
                """{"title":"The Quiet Part","premise":"A dispatcher waits."}""",
                batchId: "batch-1");

            var loaded = await store.ReadAsync(job.Id);
            var listed = Assert.Single(await store.ListAsync());

            Assert.Equal(job.Id, loaded.Id);
            Assert.Equal(job.CreatedAt, loaded.CreatedAt);
            Assert.Equal(job.Stages, loaded.Stages);
            Assert.Equal(job.Id, listed.Id);
            Assert.Equal(JobStatus.Pending, loaded.Status);
            Assert.Equal("episode-1", loaded.EpisodeId);
            Assert.Equal("batch-1", loaded.BatchId);
            Assert.Equal(
                new[]
                {
                    JobStageKind.Plan,
                    JobStageKind.Draft,
                    JobStageKind.Qa,
                },
                loaded.Stages.Select(stage => stage.Kind));
            Assert.All(loaded.Stages, stage =>
                Assert.Equal(JobStageStatus.Pending, stage.Status));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Pending_cancel_is_durable_and_idempotent()
    {
        var root = NewRoot();
        try
        {
            var store = new JobStore(root, new FixedTimeProvider(SampleData.Now));
            var job = await store.CreateAsync(
                "demo",
                null,
                Path.Combine(root, "brief.json"),
                """{"title":"The Quiet Part","premise":"A dispatcher waits."}""");

            var cancelled = await store.RequestCancelAsync(job.Id);
            var repeated = await store.RequestCancelAsync(job.Id);

            Assert.Equal(JobStatus.Cancelled, cancelled.Status);
            Assert.Equal(JobStatus.Cancelled, repeated.Status);
            Assert.False(repeated.CancelRequested);
            Assert.Equal(cancelled.UpdatedAt, repeated.UpdatedAt);
            Assert.Equal(0, cancelled.Progress);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Rejects_an_unknown_job()
    {
        var root = NewRoot();
        try
        {
            var store = new JobStore(root, new FixedTimeProvider(SampleData.Now));

            await Assert.ThrowsAsync<FileNotFoundException>(() =>
                store.ReadAsync("job-missing"));
        }
        finally
        {
            Delete(root);
        }
    }

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-jobs-{Guid.NewGuid():N}");

    private static void Delete(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
