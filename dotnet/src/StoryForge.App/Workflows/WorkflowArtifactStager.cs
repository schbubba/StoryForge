namespace StoryForge.App.Workflows;

/// <summary>One artifact reference returned by the Python workflow runtime.</summary>
public sealed record WorkflowStagedArtifact(
    string ArtifactId,
    string Sha256,
    string MediaType,
    string Path,
    long ByteLength);

/// <summary>Stores workflow input bytes in the runtime artifact store.</summary>
public interface IWorkflowArtifactStager
{
    Task<WorkflowStagedArtifact> StageAsync(
        byte[] content,
        string mediaType,
        CancellationToken cancellationToken = default);
}

/// <summary>A staging refusal with the HTTP status the host route returns.</summary>
public sealed class WorkflowArtifactStagingException : Exception
{
    public WorkflowArtifactStagingException(int statusCode, string message)
        : base(message)
    {
        StatusCode = statusCode;
    }

    public int StatusCode { get; }
}
