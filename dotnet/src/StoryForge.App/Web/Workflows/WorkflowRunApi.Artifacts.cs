using StoryForge.Core.Workflows;

namespace StoryForge.App.Web.Workflows;

public sealed partial class WorkflowRunApi
{
    /// <summary>Step-result artifacts of one run, or null when the run is absent.</summary>
    public IReadOnlyList<WorkflowRunArtifactDto>? Artifacts(string runId)
    {
        var run = _runs.Store.GetRun(runId);
        if (run is null)
        {
            return null;
        }

        // A declared output names the artifact family of its own slot: the
        // JSON result for a structured output, or the binary slot for a media
        // output. A binary output that was not ingested (for example a JSON
        // manifest model) stays on the JSON result as its fallback.
        var artifacts = _runs.Store.ListArtifacts(runId);
        var loaded = _loader.Load(run.ResolvedPackagePath);
        var outputNames = artifacts.ToDictionary(
            artifact => artifact,
            _ => new List<string>());
        if (loaded.IsValid && loaded.Package is not null)
        {
            var modelsByPath = loaded.Package.Models.ToDictionary(
                model => model.SourcePath,
                model => model.Kind,
                StringComparer.Ordinal);
            var groups = artifacts.GroupBy(artifact =>
                (artifact.StepId, artifact.Attempt));
            foreach (var group in groups)
            {
                var stepArtifacts = group.ToArray();
                foreach (var output in loaded.Package.Outputs.Where(output =>
                    string.Equals(
                        output.SourceStep,
                        group.Key.StepId,
                        StringComparison.Ordinal)))
                {
                    var isBinary = modelsByPath.TryGetValue(
                            output.ModelPath,
                            out var kind)
                        && kind == WorkflowDataKind.Binary;
                    var sourceOutput = output.SourceOutput;
                    var binaryArtifacts = isBinary && sourceOutput.Length > 0
                        ? stepArtifacts.Where(artifact =>
                            string.Equals(
                                artifact.Slot,
                                sourceOutput,
                                StringComparison.Ordinal)
                            || artifact.Slot.StartsWith(
                                sourceOutput + ":",
                                StringComparison.Ordinal)).ToArray()
                        : [];
                    if (binaryArtifacts.Length > 0)
                    {
                        foreach (var binary in binaryArtifacts)
                        {
                            outputNames[binary].Add(output.Name);
                        }

                        continue;
                    }

                    var jsonArtifact = stepArtifacts.FirstOrDefault(artifact =>
                        artifact.Slot.Length == 0);
                    if (jsonArtifact is not null)
                    {
                        outputNames[jsonArtifact].Add(output.Name);
                    }
                }
            }
        }

        return artifacts
            .Select(artifact => new WorkflowRunArtifactDto(
                artifact.StepId,
                artifact.Attempt,
                artifact.ArtifactId,
                artifact.MediaType,
                artifact.ByteLength,
                artifact.Source,
                artifact.CreatedAt,
                outputNames[artifact].ToArray()))
            .ToArray();
    }

}
