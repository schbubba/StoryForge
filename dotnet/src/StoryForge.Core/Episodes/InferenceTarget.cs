namespace StoryForge.Core.Episodes;

/// <summary>
/// Optional provider and model selection for one inference request. Both values
/// are passed through to the service; when neither is set the service selects.
/// </summary>
public sealed record InferenceTarget(string? ProviderId = null, string? ModelId = null)
{
    public bool IsSpecified =>
        !string.IsNullOrWhiteSpace(ProviderId) || !string.IsNullOrWhiteSpace(ModelId);
}
