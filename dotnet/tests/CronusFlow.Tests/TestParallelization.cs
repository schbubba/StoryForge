using Xunit;

// Host, HTTP, SQLite and timing assertions share one test process and are
// sensitive to CPU and disk contention. Running classes sequentially keeps the
// C# client job deterministic on slower Windows and CI runners.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
