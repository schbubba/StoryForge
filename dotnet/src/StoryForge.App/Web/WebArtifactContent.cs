using StoryForge.App.Storage;
using StoryForge.Core.Artifacts;

namespace StoryForge.App.Web;

/// <summary>
/// Read-only artifact content for the review UI. Production uses
/// <see cref="ProjectArtifactContentView"/>; tests can substitute fixture content
/// without writing revision or draft files.
/// </summary>
public interface IWebArtifactContent
{
    Task<ProjectArtifactContent> ReadAsync(
        string projectDirectory,
        ArtifactNode node,
        CancellationToken cancellationToken = default);

    Task<StoredQaReport?> ReadQaAsync(
        string projectDirectory,
        ArtifactNode node,
        CancellationToken cancellationToken = default);
}

/// <summary>Reads the exact stored content and QA report for a graph version.</summary>
public sealed class ProjectArtifactContentView : IWebArtifactContent
{
    private readonly ProjectArtifactContentReader _reader;

    public ProjectArtifactContentView(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        Clock = clock;
        _reader = new ProjectArtifactContentReader(new RevisionStore(), clock);
    }

    public TimeProvider Clock { get; }

    public Task<ProjectArtifactContent> ReadAsync(
        string projectDirectory,
        ArtifactNode node,
        CancellationToken cancellationToken = default) =>
        _reader.ReadAsync(projectDirectory, node, cancellationToken);

    public Task<StoredQaReport?> ReadQaAsync(
        string projectDirectory,
        ArtifactNode node,
        CancellationToken cancellationToken = default) =>
        _reader.ReadQaAsync(projectDirectory, node, cancellationToken);
}
