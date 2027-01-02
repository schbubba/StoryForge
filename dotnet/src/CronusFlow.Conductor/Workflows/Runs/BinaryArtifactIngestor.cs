using System.Security.Cryptography;
using System.Text.Json.Nodes;
using CronusFlow.Core.Workflows;

namespace CronusFlow.Conductor.Workflows.Runs;

/// <summary>
/// Reads successful step binary outputs from the runtime, verifies their
/// identity and stores their bytes as project artifact files. A runtime read,
/// media-type or hash failure becomes a step diagnostic so the JSON step
/// result is still kept.
/// </summary>
public sealed class BinaryArtifactIngestor
{
    private readonly WorkflowRunStore _store;
    private readonly IWorkflowArtifactReader? _reader;

    public BinaryArtifactIngestor(
        WorkflowRunStore store,
        IWorkflowArtifactReader? reader)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _reader = reader;
    }

    public async Task<IReadOnlyList<WorkflowArtifactRecord>> PrepareAsync(
        string runId,
        string stepId,
        int attempt,
        IReadOnlyDictionary<string, JsonNode?> outputs,
        ICollection<string> diagnostics,
        bool skipRecorded,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(outputs);
        ArgumentNullException.ThrowIfNull(diagnostics);
        var artifacts = new List<WorkflowArtifactRecord>();
        var references = ArtifactSlot.FindBinaryArtifacts(outputs);
        if (references.Count == 0)
        {
            return artifacts;
        }

        if (_reader is null)
        {
            foreach (var reference in references)
            {
                diagnostics.Add(
                    $"Step '{stepId}' binary output '{reference.DisplayPath}' "
                    + "could not be stored as a project artifact.");
            }

            return artifacts;
        }

        var existing = skipRecorded
            ? _store.ListArtifacts(runId)
                .Where(item =>
                    string.Equals(item.StepId, stepId, StringComparison.Ordinal)
                    && item.Attempt == attempt)
                .Select(item => item.Slot)
                .ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        var run = _store.GetRun(runId);
        var projectId = run?.ProjectId;
        var organizationId = run?.OrganizationId;
        foreach (var reference in references)
        {
            if (skipRecorded && existing.Contains(reference.Slot))
            {
                continue;
            }

            try
            {
                var content = await _reader
                    .ReadAsync(reference.ArtifactId, cancellationToken)
                    .ConfigureAwait(false);
                var mediaType = ArtifactSlot.NormalizeMediaType(content.MediaType);
                if (!ArtifactSlot.IsValidMediaType(mediaType)
                    || !string.Equals(
                        mediaType,
                        ArtifactSlot.NormalizeMediaType(reference.MediaType),
                        StringComparison.Ordinal))
                {
                    diagnostics.Add(
                        $"Step '{stepId}' binary output '{reference.DisplayPath}' "
                        + "has an unsupported media type.");
                    continue;
                }

                var bytes = content.Bytes;
                var digest = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                if (bytes.LongLength != reference.ByteLength
                    || !string.Equals(digest, reference.Sha256, StringComparison.Ordinal))
                {
                    diagnostics.Add(
                        $"Step '{stepId}' binary output '{reference.DisplayPath}' "
                        + "did not match its recorded hash.");
                    continue;
                }

                var relativePath = _store.WriteArtifactContent(
                    organizationId,
                    projectId,
                    digest,
                    ArtifactFileWriter.ExtensionFor(mediaType),
                    bytes,
                    mediaType);
                artifacts.Add(new WorkflowArtifactRecord(
                    runId,
                    stepId,
                    attempt,
                    digest,
                    mediaType,
                    relativePath,
                    bytes.LongLength,
                    $"step:{stepId}#{attempt}",
                    DateTimeOffset.UtcNow,
                    reference.Slot));
                existing.Add(reference.Slot);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (WorkflowArtifactReadException)
            {
                diagnostics.Add(
                    $"Step '{stepId}' binary output '{reference.DisplayPath}' "
                    + "could not be stored as a project artifact.");
            }
        }

        return artifacts;
    }
}
