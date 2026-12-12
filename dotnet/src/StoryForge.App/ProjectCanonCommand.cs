using System.Globalization;
using StoryForge.App.Storage.Projects;
using StoryForge.ShortDrama.Story;

namespace StoryForge.App;

/// <summary>A canon fact to propose, with its provenance and optional supersede link.</summary>
public sealed record CanonFactEdit(
    string Statement,
    string Subject,
    string Source,
    string? SupersedesId = null);

/// <summary>
/// Proposes, lists and shows canon facts, and records their approval or
/// rejection. Every write loads the bible for writing so an older project
/// migrates first, and saves it through
/// <see cref="SqliteProjectStore.SaveStoryBibleAsync"/>.
/// </summary>
public sealed class ProjectCanonCommand
{
    private readonly SqliteProjectStore _store;
    private readonly TimeProvider _clock;

    public ProjectCanonCommand(SqliteProjectStore store, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(clock);

        _store = store;
        _clock = clock;
    }

    /// <summary>Records a proposed fact; only an explicit decision makes it canon.</summary>
    /// <exception cref="InvalidDataException">
    /// The project or a fact field is unusable, the id already exists, or the
    /// superseded fact is missing.
    /// </exception>
    public async Task<int> ProposeAsync(
        string projectId,
        string factId,
        CanonFactEdit edit,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(output);

        var bible = await _store
            .LoadStoryBibleForWritingAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        if (bible.FindCanonFact(factId) is not null)
        {
            throw new InvalidDataException(
                $"Canon fact '{factId}' already exists in project '{projectId}'.");
        }

        if (edit.SupersedesId is not null && bible.FindCanonFact(edit.SupersedesId) is null)
        {
            throw new InvalidDataException(
                $"Canon fact '{edit.SupersedesId}' does not exist in project '{projectId}'.");
        }

        var fact = CanonFact.Create(
            factId,
            edit.Statement,
            edit.Subject,
            edit.Source,
            _clock.GetUtcNow(),
            edit.SupersedesId);
        await _store
            .SaveStoryBibleAsync(projectId, bible.WithCanonFact(fact), cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync($"project: {projectId}").ConfigureAwait(false);
        await output.WriteLineAsync($"canon: {fact.Id}").ConfigureAwait(false);
        await output.WriteLineAsync($"status: {StatusLabel(fact.Status)}").ConfigureAwait(false);
        await output.WriteLineAsync($"subject: {fact.Subject}").ConfigureAwait(false);
        await output.WriteLineAsync($"source: {fact.Source}").ConfigureAwait(false);
        await output.WriteLineAsync(
                $"supersedes: {fact.SupersedesId ?? "(none)"}")
            .ConfigureAwait(false);
        return 0;
    }

    /// <summary>Prints one row per fact with its approval state.</summary>
    public async Task<int> ListAsync(
        string projectId,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);

        var bible = await _store
            .LoadStoryBibleAsync(projectId, cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync($"project: {projectId}").ConfigureAwait(false);
        await output.WriteLineAsync(
                $"count: {bible.CanonFacts.Count.ToString(CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                "id\tstatus\tsubject\tsupersedes\tsuperseded-by")
            .ConfigureAwait(false);

        foreach (var fact in bible.CanonFacts)
        {
            await output.WriteLineAsync(
                    $"{fact.Id}\t{StatusLabel(fact.Status)}\t{fact.Subject}\t"
                    + $"{fact.SupersedesId ?? "(none)"}\t"
                    + (bible.FindSuperseding(fact.Id)?.Id ?? "(none)"))
                .ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>Prints one fact with its provenance and decision.</summary>
    /// <exception cref="InvalidDataException">The fact does not exist.</exception>
    public async Task<int> ShowAsync(
        string projectId,
        string factId,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);

        var bible = await _store
            .LoadStoryBibleAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var fact = Require(bible, projectId, factId);

        await output.WriteLineAsync($"project: {projectId}").ConfigureAwait(false);
        await output.WriteLineAsync($"canon: {fact.Id}").ConfigureAwait(false);
        await output.WriteLineAsync($"status: {StatusLabel(fact.Status)}").ConfigureAwait(false);
        await output.WriteLineAsync($"subject: {fact.Subject}").ConfigureAwait(false);
        await output.WriteLineAsync($"statement: {fact.Statement}").ConfigureAwait(false);
        await output.WriteLineAsync($"source: {fact.Source}").ConfigureAwait(false);
        await output.WriteLineAsync(
                $"supersedes: {fact.SupersedesId ?? "(none)"}")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"superseded by: {bible.FindSuperseding(fact.Id)?.Id ?? "(none)"}")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"created: {fact.CreatedAt.ToString("O", CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"decided: {fact.DecidedAt?.ToString("O", CultureInfo.InvariantCulture) ?? "(none)"}")
            .ConfigureAwait(false);
        await output.WriteLineAsync($"note: {fact.DecisionNote ?? "(none)"}")
            .ConfigureAwait(false);
        return 0;
    }

    /// <summary>Approves a proposed fact, making it authoritative canon.</summary>
    /// <exception cref="InvalidDataException">
    /// The fact does not exist or was already decided.
    /// </exception>
    public Task<int> ApproveAsync(
        string projectId,
        string factId,
        string? note,
        TextWriter output,
        CancellationToken cancellationToken = default) =>
        DecideAsync(
            projectId,
            factId,
            CanonFactStatus.Approved,
            note,
            output,
            cancellationToken);

    /// <summary>Rejects a proposed fact; it never becomes authoritative.</summary>
    /// <exception cref="InvalidDataException">
    /// The fact does not exist or was already decided.
    /// </exception>
    public Task<int> RejectAsync(
        string projectId,
        string factId,
        string? note,
        TextWriter output,
        CancellationToken cancellationToken = default) =>
        DecideAsync(
            projectId,
            factId,
            CanonFactStatus.Rejected,
            note,
            output,
            cancellationToken);

    private async Task<int> DecideAsync(
        string projectId,
        string factId,
        CanonFactStatus status,
        string? note,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(output);

        var bible = await _store
            .LoadStoryBibleForWritingAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var fact = Require(bible, projectId, factId);
        if (fact.Status != CanonFactStatus.Proposed)
        {
            throw new InvalidDataException(
                $"Canon fact '{fact.Id}' is already {StatusLabel(fact.Status)} "
                + $"in project '{projectId}'.");
        }

        var decided = fact.Decide(status, _clock.GetUtcNow(), note);
        await _store
            .SaveStoryBibleAsync(projectId, bible.WithCanonFact(decided), cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync($"project: {projectId}").ConfigureAwait(false);
        await output.WriteLineAsync($"canon: {decided.Id}").ConfigureAwait(false);
        await output.WriteLineAsync($"status: {StatusLabel(decided.Status)}")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"decided: {decided.DecidedAt?.ToString("O", CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);
        await output.WriteLineAsync($"note: {decided.DecisionNote ?? "(none)"}")
            .ConfigureAwait(false);
        return 0;
    }

    private static CanonFact Require(StoryBible bible, string projectId, string factId) =>
        bible.FindCanonFact(factId)
        ?? throw new InvalidDataException(
            $"Canon fact '{factId}' does not exist in project '{projectId}'.");

    private static string StatusLabel(CanonFactStatus status) =>
        status.ToString().ToLowerInvariant();
}
