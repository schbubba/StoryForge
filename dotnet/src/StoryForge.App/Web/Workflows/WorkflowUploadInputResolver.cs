using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StoryForge.App.Workflows;
using StoryForge.App.Web.Uploads;
using StoryForge.Conductor.Workflows;
using StoryForge.Core.Workflows;

namespace StoryForge.App.Web.Workflows;

/// <summary>
/// Turns a project upload reference in run inputs into the value the workflow
/// needs. Binary inputs are staged in the runtime artifact store; text inputs
/// receive UTF-8 text and object inputs receive parsed JSON. The upload must
/// belong to the run's project and still match its artifact id.
/// </summary>
public sealed class WorkflowUploadInputResolver
{
    /// <summary>The property a client sends to name a project upload.</summary>
    public const string UploadReferenceProperty = "uploadArtifactId";

    private readonly UploadService _uploads;
    private readonly IWorkflowArtifactStager _stager;

    public WorkflowUploadInputResolver(
        UploadService uploads,
        IWorkflowArtifactStager stager)
    {
        ArgumentNullException.ThrowIfNull(uploads);
        ArgumentNullException.ThrowIfNull(stager);

        _uploads = uploads;
        _stager = stager;
    }

    public async Task<IReadOnlyDictionary<string, JsonNode?>> ResolveAsync(
        WorkflowPackage package,
        string projectId,
        IReadOnlyDictionary<string, JsonNode?> inputs,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(inputs);

        var modelsByPath = package.Models.ToDictionary(
            model => model.SourcePath,
            StringComparer.Ordinal);
        var resolved = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (var pair in inputs)
        {
            resolved[pair.Key] = pair.Value?.DeepClone();
        }

        foreach (var input in package.Inputs)
        {
            if (!resolved.TryGetValue(input.Name, out var value)
                || value is not JsonObject reference
                || !reference.TryGetPropertyValue(
                    UploadReferenceProperty,
                    out var uploadNode))
            {
                continue;
            }

            if (uploadNode is not JsonValue uploadValue
                || !uploadValue.TryGetValue<string>(out var rawId)
                || string.IsNullOrWhiteSpace(rawId))
            {
                throw new ArgumentException(
                    $"Workflow input '{input.Name}' uploadArtifactId must be a "
                    + "non-empty string.");
            }

            var uploadId = rawId.Trim();
            if (!IsArtifactId(uploadId))
            {
                throw new ArgumentException(
                    $"Workflow input '{input.Name}' uploadArtifactId must be 64 "
                    + "lowercase hex characters.");
            }

            var upload = _uploads.Get(projectId, uploadId)
                ?? throw new KeyNotFoundException(
                    $"Upload '{uploadId}' was not found in project '{projectId}'.");
            var actualId = Convert.ToHexString(SHA256.HashData(upload.Bytes))
                .ToLowerInvariant();
            if (!string.Equals(actualId, uploadId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Upload '{uploadId}' does not match its stored content.");
            }

            if (!modelsByPath.TryGetValue(input.ModelPath, out var model))
            {
                continue;
            }

            switch (model.Kind)
            {
                case WorkflowDataKind.Binary:
                    var staged = await _stager
                        .StageAsync(upload.Bytes, upload.MediaType, cancellationToken)
                        .ConfigureAwait(false);
                    resolved[input.Name] = new JsonObject
                    {
                        ["artifactId"] = staged.ArtifactId,
                        ["sha256"] = staged.Sha256,
                        ["mediaType"] = staged.MediaType,
                        ["path"] = staged.Path,
                        ["byteLength"] = staged.ByteLength,
                    };
                    break;
                case WorkflowDataKind.Text:
                    string content;
                    try
                    {
                        content = new UTF8Encoding(false, true).GetString(upload.Bytes);
                    }
                    catch (DecoderFallbackException exception)
                    {
                        throw new ArgumentException(
                            $"Upload '{uploadId}' is not UTF-8 text for workflow "
                            + $"input '{input.Name}'.",
                            exception);
                    }

                    resolved[input.Name] = JsonValue.Create(content);
                    break;
                default:
                    JsonNode? parsed;
                    try
                    {
                        parsed = JsonNode.Parse(upload.Bytes.AsSpan());
                    }
                    catch (JsonException exception)
                    {
                        throw new ArgumentException(
                            $"Upload '{uploadId}' is not a JSON object for workflow "
                            + $"input '{input.Name}'.",
                            exception);
                    }

                    if (parsed is not JsonObject)
                    {
                        throw new ArgumentException(
                            $"Upload '{uploadId}' must contain a JSON object for "
                            + $"workflow input '{input.Name}'.");
                    }

                    resolved[input.Name] = parsed;
                    break;
            }
        }

        return resolved;
    }

    private static bool IsArtifactId(string value) =>
        value.Length == 64 && value.All(char.IsAsciiHexDigitLower);
}
