namespace InferencePlatform.Contracts.Models;

/// <summary>Lifecycle state of a model as seen through the inference service.</summary>
public enum ModelState
{
    Unknown = 0,
    NotLoaded,
    Loading,
    Loaded,
    Unloading,
    /// <summary>The provider owns the process; the service cannot load or unload it.</summary>
    Unmanaged,
    Error,
}

/// <summary>Where a provider runs. Never inferred from a URL.</summary>
public enum Locality
{
    Unknown = 0,
    Local,
    Cloud,
}

/// <summary>Ranking objective for model selection, given measured scores.</summary>
public enum SelectionObjective
{
    Balanced = 0,
    Quality,
    Cost,
    Latency,
}

/// <summary>Availability of a registered provider.</summary>
public enum ProviderStatus
{
    Unknown = 0,
    Available,
    Degraded,
    Unavailable,
    Error,
}

/// <summary>Health of a service or provider check.</summary>
public enum HealthStatus
{
    Unknown = 0,
    Healthy,
    Degraded,
    Unhealthy,
}

/// <summary>Role of a chat message.</summary>
public enum MessageRole
{
    System = 0,
    User,
    Assistant,
    Tool,
}

/// <summary>Why generation stopped.</summary>
public enum FinishReason
{
    Unknown = 0,
    Stop,
    Length,
    ToolCalls,
    ContentFilter,
    Error,
}

/// <summary>How the model may use the supplied tools.</summary>
public enum ToolChoice
{
    Auto = 0,
    None,
    Required,
}

/// <summary>Requested response shape.</summary>
public enum ResponseFormatType
{
    Text = 0,
    JsonObject,
    JsonSchema,
}

/// <summary>
/// Capability identifiers this contract understands.
/// </summary>
/// <remarks>
/// Requests are strongly typed because the service rejects unknown identifiers.
/// Reports are not: see <see cref="ModelCapabilities.Values"/>, which stays an
/// open string list so a newer provider capability is never silently dropped.
/// </remarks>
public enum Capability
{
    TextGeneration = 0,
    Chat,
    Streaming,
    StructuredOutput,
    ToolCalling,
    MessageNames,
    ModelLoading,
    Reasoning,
    Logprobs,
    StopSequences,
    Seed,
    TopK,
    Penalties,
}

/// <summary>Input or output modality.</summary>
public enum Modality
{
    Text = 0,
    Image,
    Audio,
}

/// <summary>Kind of Server-Sent Event frame.</summary>
public enum StreamEventKind
{
    Metadata = 0,
    Delta,
    Done,
    Error,
}
