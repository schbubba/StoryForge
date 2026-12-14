using StoryForge.Conductor.Workflows.Runs;

namespace StoryForge.App.Web.Projects;

/// <summary>
/// Summarizes the latest version of every artifact family and evaluates the
/// QA gate. The same project state always produces the same summary and
/// blockers.
/// </summary>
internal sealed class QaSummary
{
    private readonly WorkflowRunStore _store;

    public QaSummary(WorkflowRunStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
    }

    /// <summary>Summarizes the latest version of every artifact family in one pass.</summary>
    public QaSummaryDto Summarize(string projectId)
    {
        var latest = _store.ListLatestProjectArtifactsWithDecisions(projectId);
        var approved = 0;
        var rejected = 0;
        var pending = 0;
        var blockers = new List<QaBlockerDto>();
        foreach (var (artifact, decision) in latest)
        {
            if (decision is null)
            {
                pending++;
                blockers.Add(new QaBlockerDto(
                    "artifact-not-approved",
                    artifact.ArtifactId,
                    artifact.Version,
                    $"Artifact '{artifact.ArtifactId}@{artifact.Version}' has no decision."));
            }
            else if (decision.Decision == "approved")
            {
                approved++;
            }
            else
            {
                rejected++;
                blockers.Add(new QaBlockerDto(
                    "artifact-rejected",
                    artifact.ArtifactId,
                    artifact.Version,
                    $"Artifact '{artifact.ArtifactId}@{artifact.Version}' was rejected."));
            }
        }

        return new QaSummaryDto(
            latest.Count,
            approved,
            rejected,
            pending,
            blockers);
    }

    /// <summary>The gate is ready only when the summary has no blockers.</summary>
    public static QaGateDto Gate(QaSummaryDto summary) =>
        new(summary.Blockers.Count == 0, summary.Blockers);
}
