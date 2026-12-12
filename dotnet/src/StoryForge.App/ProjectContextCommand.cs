using System.Globalization;
using StoryForge.App.Storage.Projects;
using StoryForge.ShortDrama.Context;
using StoryForge.ShortDrama.Projects;

namespace StoryForge.App;

/// <summary>
/// Prints the assembled episode context and why each item was included,
/// without contacting the inference service or writing to the project.
/// </summary>
public sealed class ProjectContextCommand
{
    private readonly SqliteProjectStore _store;
    private readonly EpisodeContextAssembler _assembler;

    public ProjectContextCommand(
        SqliteProjectStore store,
        EpisodeContextAssembler assembler)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(assembler);

        _store = store;
        _assembler = assembler;
    }

    /// <returns>0 when every required item resolved and fit; 3 otherwise.</returns>
    /// <exception cref="ContextBudgetExceededException">
    /// The required context does not fit the configured budget.
    /// </exception>
    public async Task<int> ExecuteAsync(
        string projectId,
        string episodeId,
        string briefPath,
        int? maxCharacters,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(episodeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(briefPath);
        ArgumentNullException.ThrowIfNull(output);

        var brief = await BriefFile.ReadAsync(briefPath, cancellationToken)
            .ConfigureAwait(false);
        var hierarchy = await _store.LoadHierarchyAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var episode = hierarchy.Episodes.FirstOrDefault(candidate => string.Equals(
            candidate.Id, episodeId.Trim(), StringComparison.Ordinal))
            ?? throw new InvalidDataException(
                $"Episode '{episodeId}' does not exist in project '{projectId}'.");
        var bible = await _store.LoadStoryBibleAsync(projectId, cancellationToken)
            .ConfigureAwait(false);

        var bundle = _assembler.Assemble(brief, episode, hierarchy, bible, maxCharacters);

        await output.WriteLineAsync($"project: {projectId}").ConfigureAwait(false);
        await output.WriteLineAsync($"episode: {episode.Id}").ConfigureAwait(false);
        await output.WriteLineAsync($"title: {episode.Title}").ConfigureAwait(false);
        await output.WriteLineAsync(
                $"budget: {bundle.CharacterCount.ToString(CultureInfo.InvariantCulture)}"
                + $"/{bundle.MaxCharacters.ToString(CultureInfo.InvariantCulture)} characters")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"characters: {bundle.Characters.Count.ToString(CultureInfo.InvariantCulture)} "
                + $"(required {bundle.Characters.Count(item => item.IsRequired).ToString(CultureInfo.InvariantCulture)})")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"locations: {bundle.Locations.Count.ToString(CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"canon: {bundle.CanonFacts.Count.ToString(CultureInfo.InvariantCulture)} "
                + $"(required {bundle.CanonFacts.Count(item => item.IsRequired).ToString(CultureInfo.InvariantCulture)})")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"events: {bundle.Events.Count.ToString(CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"constraints: {bundle.Constraints.Count.ToString(CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);

        await output.WriteLineAsync("included:").ConfigureAwait(false);
        foreach (var item in bundle.Characters)
        {
            await output.WriteLineAsync(
                    $"  character {item.Character.Id}: {item.Reason}")
                .ConfigureAwait(false);
        }

        foreach (var item in bundle.Locations)
        {
            await output.WriteLineAsync(
                    $"  location {item.Location.Id}: {item.Reason}")
                .ConfigureAwait(false);
        }

        foreach (var item in bundle.CanonFacts)
        {
            await output.WriteLineAsync($"  canon {item.Fact.Id}: {item.Reason}")
                .ConfigureAwait(false);
        }

        foreach (var item in bundle.Events)
        {
            await output.WriteLineAsync(
                    $"  event {item.LocationId}/{item.Change.ChangedAt:O}: {item.Reason}")
                .ConfigureAwait(false);
        }

        foreach (var item in bundle.Constraints)
        {
            await output.WriteLineAsync($"  constraint: {item.Reason}").ConfigureAwait(false);
        }

        if (bundle.Omissions.Count > 0)
        {
            await output.WriteLineAsync("omitted:").ConfigureAwait(false);
            foreach (var item in bundle.Omissions)
            {
                await output.WriteLineAsync(
                        $"  {item.Kind} {item.Id}: {item.Reason}")
                    .ConfigureAwait(false);
            }
        }

        if (bundle.Unresolved.Count > 0)
        {
            await output.WriteLineAsync("unresolved:").ConfigureAwait(false);
            foreach (var item in bundle.Unresolved)
            {
                await output.WriteLineAsync(
                        $"  {item.Kind} {item.Id}: {item.Reason}")
                    .ConfigureAwait(false);
            }
        }

        await output.WriteLineAsync(
                bundle.HasUnresolvedRequired
                    ? $"context: failed ({bundle.Unresolved.Count} unresolved required)"
                    : "context: ok")
            .ConfigureAwait(false);
        await output.WriteLineAsync("context:").ConfigureAwait(false);
        await output.WriteAsync(bundle.Text).ConfigureAwait(false);

        return bundle.HasUnresolvedRequired ? 3 : 0;
    }
}
