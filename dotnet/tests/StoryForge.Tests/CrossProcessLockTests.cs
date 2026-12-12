using System.Text.Json;
using System.Text.Json.Serialization;
using StoryForge.App.Storage;
using StoryForge.ShortDrama.Jobs;
using StoryForge.ShortDrama.Qa;

namespace StoryForge.Tests;

/// <summary>
/// The batch and QA stores had only a static in-process semaphore. These tests
/// hold their lock file with a second handle, which is what another process
/// holding it looks like to the OS, and prove the store waits for it rather
/// than reading and overwriting stale data.
/// </summary>
public sealed class CrossProcessLockTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    [Fact]
    public async Task Batch_update_waits_for_the_other_process_and_keeps_both_changes()
    {
        var root = NewRoot();
        try
        {
            var clock = TimeProvider.System;
            var store = new BatchReportStore(root, clock, TimeSpan.FromSeconds(5));
            await store.CreateAsync(NewReport(
                clock.GetUtcNow(), Item("episode-1"), Item("episode-2")));
            var reportPath = Path.Combine(store.Directory, "batch-1", "batch.json");
            var held = await PathLock.AcquireAsync(
                Path.Combine(store.Directory, "batch-1", ".lock"),
                TimeSpan.FromSeconds(1));

            var pending = store.UpdateItemAsync(
                "batch-1",
                "episode-1",
                item => item with { Status = BatchItemStatus.Completed });
            await Task.Delay(150);
            Assert.False(pending.IsCompleted);

            // What the other process writes while it holds the lock.
            var other = NewReport(
                clock.GetUtcNow(),
                Item("episode-1"),
                Item("episode-2") with { Status = BatchItemStatus.Failed });
            await File.WriteAllTextAsync(
                reportPath, JsonSerializer.Serialize(other, JsonOptions));
            await held.DisposeAsync();

            await pending;
            var stored = await store.ReadAsync("batch-1");
            Assert.Equal(BatchItemStatus.Completed, stored.Item("episode-1").Status);
            Assert.Equal(BatchItemStatus.Failed, stored.Item("episode-2").Status);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task A_held_batch_lock_times_out_with_a_clear_error()
    {
        var root = NewRoot();
        try
        {
            var clock = TimeProvider.System;
            var store = new BatchReportStore(
                root, clock, TimeSpan.FromMilliseconds(200));
            await store.CreateAsync(
                NewReport(clock.GetUtcNow(), Item("episode-1")));
            var held = await PathLock.AcquireAsync(
                Path.Combine(store.Directory, "batch-1", ".lock"),
                TimeSpan.FromSeconds(1));
            try
            {
                var error = await Assert.ThrowsAsync<TimeoutException>(() =>
                    store.UpdateItemAsync(
                        "batch-1",
                        "episode-1",
                        item => item with { Status = BatchItemStatus.Completed }));

                Assert.Contains("lock", error.Message, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(
                    BatchItemStatus.Pending,
                    (await store.ReadAsync("batch-1")).Item("episode-1").Status);
            }
            finally
            {
                await held.DisposeAsync();
            }
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Qa_sequence_numbers_stay_distinct_across_a_lock_wait()
    {
        var root = NewRoot();
        try
        {
            var directory = Path.Combine(root, "artifact");
            var store = new QaReviewStore(TimeProvider.System, TimeSpan.FromSeconds(5));
            var first = await store.WriteAsync(
                directory,
                "episode-draft",
                Hash('a'),
                QaReviewDecision.Approved,
                "reviewer",
                notes: null);
            Assert.Equal(1, first.Review.Sequence);

            var held = await PathLock.AcquireAsync(
                Path.Combine(directory, "qa", "reviews", ".lock"),
                TimeSpan.FromSeconds(1));
            var pending = store.WriteAsync(
                directory,
                "episode-draft",
                Hash('b'),
                QaReviewDecision.Approved,
                "reviewer",
                notes: null);
            await Task.Delay(150);
            Assert.False(pending.IsCompleted);
            await held.DisposeAsync();

            var second = await pending;
            Assert.Equal(2, second.Review.Sequence);
            var all = await store.ReadAllAsync(directory);
            Assert.Equal(
                new long[] { 1, 2 },
                all.Select(stored => stored.Review.Sequence).ToArray());
        }
        finally
        {
            Delete(root);
        }
    }

    private static BatchReport NewReport(
        DateTimeOffset now,
        params BatchReportItem[] items) => new()
    {
        Id = "batch-1",
        ProjectId = "demo",
        RequestedConcurrency = 1,
        Concurrency = 1,
        QaSamplePlan = "none",
        CreatedAt = now,
        UpdatedAt = now,
        Items = items,
    };

    private static BatchReportItem Item(string episodeId) => new()
    {
        EpisodeId = episodeId,
        BriefPath = $"briefs/{episodeId}.json",
    };

    private static string Hash(char character) => new(character, 64);

    private static string NewRoot() => Path.Combine(
        Path.GetTempPath(),
        "storyforge-lock-tests",
        Guid.NewGuid().ToString("N"));

    private static void Delete(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
