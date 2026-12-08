using InferencePlatform.Contracts;
using Contract = InferencePlatform.Contracts.Models;
using Wire = InferencePlatform.Generated.Models;

namespace InferencePlatform.Client.Internal;

/// <summary>
/// Explicit enum bridges between generated wire enums and the published
/// contract enums. Explicit switches are used rather than name parsing so a
/// generator rename becomes a compile error instead of a silent remap.
/// </summary>
internal static class WireEnums
{
    public static Contract.ModelState ToContract(Wire.ModelState? value) => value switch
    {
        Wire.ModelState.Not_loaded => Contract.ModelState.NotLoaded,
        Wire.ModelState.Loading => Contract.ModelState.Loading,
        Wire.ModelState.Loaded => Contract.ModelState.Loaded,
        Wire.ModelState.Unloading => Contract.ModelState.Unloading,
        Wire.ModelState.Unmanaged => Contract.ModelState.Unmanaged,
        Wire.ModelState.Error => Contract.ModelState.Error,
        _ => Contract.ModelState.Unknown,
    };

    public static Contract.Locality ToContract(Wire.Locality? value) => value switch
    {
        Wire.Locality.Local => Contract.Locality.Local,
        Wire.Locality.Cloud => Contract.Locality.Cloud,
        _ => Contract.Locality.Unknown,
    };

    public static Contract.ProviderStatus ToContract(Wire.ProviderStatus? value) => value switch
    {
        Wire.ProviderStatus.Available => Contract.ProviderStatus.Available,
        Wire.ProviderStatus.Degraded => Contract.ProviderStatus.Degraded,
        Wire.ProviderStatus.Unavailable => Contract.ProviderStatus.Unavailable,
        Wire.ProviderStatus.Error => Contract.ProviderStatus.Error,
        _ => Contract.ProviderStatus.Unknown,
    };

    public static Contract.HealthStatus ToContract(Wire.HealthStatus? value) => value switch
    {
        Wire.HealthStatus.Healthy => Contract.HealthStatus.Healthy,
        Wire.HealthStatus.Degraded => Contract.HealthStatus.Degraded,
        Wire.HealthStatus.Unhealthy => Contract.HealthStatus.Unhealthy,
        _ => Contract.HealthStatus.Unknown,
    };

    public static Contract.FinishReason ToContract(Wire.FinishReason? value) => value switch
    {
        Wire.FinishReason.Stop => Contract.FinishReason.Stop,
        Wire.FinishReason.Length => Contract.FinishReason.Length,
        Wire.FinishReason.Tool_calls => Contract.FinishReason.ToolCalls,
        Wire.FinishReason.Content_filter => Contract.FinishReason.ContentFilter,
        Wire.FinishReason.Error => Contract.FinishReason.Error,
        _ => Contract.FinishReason.Unknown,
    };

    public static Contract.Modality ToContract(Wire.Modality? value) => value switch
    {
        Wire.Modality.Image => Contract.Modality.Image,
        Wire.Modality.Audio => Contract.Modality.Audio,
        _ => Contract.Modality.Text,
    };

    public static Wire.Locality ToWire(Contract.Locality value) => value switch
    {
        Contract.Locality.Local => Wire.Locality.Local,
        Contract.Locality.Cloud => Wire.Locality.Cloud,
        Contract.Locality.Unknown => Wire.Locality.Unknown,
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown locality."),
    };

    public static Contract.SelectionObjective ToContract(Wire.SelectionObjective? value) => value switch
    {
        Wire.SelectionObjective.Quality => Contract.SelectionObjective.Quality,
        Wire.SelectionObjective.Cost => Contract.SelectionObjective.Cost,
        Wire.SelectionObjective.Latency => Contract.SelectionObjective.Latency,
        _ => Contract.SelectionObjective.Balanced,
    };

    public static Wire.SelectionObjective ToWire(Contract.SelectionObjective value) => value switch
    {
        Contract.SelectionObjective.Balanced => Wire.SelectionObjective.Balanced,
        Contract.SelectionObjective.Quality => Wire.SelectionObjective.Quality,
        Contract.SelectionObjective.Cost => Wire.SelectionObjective.Cost,
        Contract.SelectionObjective.Latency => Wire.SelectionObjective.Latency,
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown objective."),
    };

    public static Wire.MessageRole ToWire(Contract.MessageRole value) => value switch
    {
        Contract.MessageRole.System => Wire.MessageRole.System,
        Contract.MessageRole.User => Wire.MessageRole.User,
        Contract.MessageRole.Assistant => Wire.MessageRole.Assistant,
        Contract.MessageRole.Tool => Wire.MessageRole.Tool,
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown message role."),
    };

    public static Wire.ToolChoice ToWire(Contract.ToolChoice value) => value switch
    {
        Contract.ToolChoice.Auto => Wire.ToolChoice.Auto,
        Contract.ToolChoice.None => Wire.ToolChoice.None,
        Contract.ToolChoice.Required => Wire.ToolChoice.Required,
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown tool choice."),
    };

    public static Wire.ResponseFormatType ToWire(Contract.ResponseFormatType value) => value switch
    {
        Contract.ResponseFormatType.Text => Wire.ResponseFormatType.Text,
        Contract.ResponseFormatType.JsonObject => Wire.ResponseFormatType.Json_object,
        Contract.ResponseFormatType.JsonSchema => Wire.ResponseFormatType.Json_schema,
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown response format."),
    };

    public static Wire.Capability ToWire(Contract.Capability value) => value switch
    {
        Contract.Capability.TextGeneration => Wire.Capability.Text_generation,
        Contract.Capability.Chat => Wire.Capability.Chat,
        Contract.Capability.Streaming => Wire.Capability.Streaming,
        Contract.Capability.StructuredOutput => Wire.Capability.Structured_output,
        Contract.Capability.ToolCalling => Wire.Capability.Tool_calling,
        Contract.Capability.MessageNames => Wire.Capability.Message_names,
        Contract.Capability.ModelLoading => Wire.Capability.Model_loading,
        Contract.Capability.Reasoning => Wire.Capability.Reasoning,
        Contract.Capability.Logprobs => Wire.Capability.Logprobs,
        Contract.Capability.StopSequences => Wire.Capability.Stop_sequences,
        Contract.Capability.Seed => Wire.Capability.Seed,
        Contract.Capability.TopK => Wire.Capability.Top_k,
        Contract.Capability.Penalties => Wire.Capability.Penalties,
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown capability."),
    };

    public static Wire.MediaModality ToWire(Contract.MediaModality value) => value switch
    {
        Contract.MediaModality.Image => Wire.MediaModality.Image,
        Contract.MediaModality.Speech => Wire.MediaModality.Speech,
        Contract.MediaModality.Music => Wire.MediaModality.Music,
        Contract.MediaModality.SoundEffect => Wire.MediaModality.Sound_effect,
        Contract.MediaModality.Video => Wire.MediaModality.Video,
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown media modality."),
    };

    public static Contract.MediaModality ToContract(Wire.MediaModality? value) => value switch
    {
        Wire.MediaModality.Image => Contract.MediaModality.Image,
        Wire.MediaModality.Speech => Contract.MediaModality.Speech,
        Wire.MediaModality.Music => Contract.MediaModality.Music,
        Wire.MediaModality.Sound_effect => Contract.MediaModality.SoundEffect,
        Wire.MediaModality.Video => Contract.MediaModality.Video,
        _ => throw new InferenceServiceException(
            "The media response carries an unknown modality."),
    };

    public static Contract.MediaGenerationStatus ToContract(Wire.MediaStatus? value) => value switch
    {
        Wire.MediaStatus.Succeeded => Contract.MediaGenerationStatus.Succeeded,
        Wire.MediaStatus.Failed => Contract.MediaGenerationStatus.Failed,
        _ => throw new InferenceServiceException(
            "The media response carries a missing or unknown 'status'; a result is "
            + "never assumed to have succeeded."),
    };

    public static Contract.MediaExecution ToContract(Wire.MediaExecution? value) => value switch
    {
        Wire.MediaExecution.Local => Contract.MediaExecution.Local,
        Wire.MediaExecution.Hosted => Contract.MediaExecution.Hosted,
        _ => throw new InferenceServiceException(
            "The media response carries a missing or unknown 'provenance.execution'."),
    };
}
