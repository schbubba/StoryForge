using System.Text.Json;

namespace InferencePlatform.Contracts.Models;

/// <summary>Aggregate health of the inference service and its providers.</summary>
public sealed record ServiceHealth
{
    public required HealthStatus Status { get; init; }
    public required string Service { get; init; }
    /// <summary>Service build version. The wire contract version is separate.</summary>
    public required string Version { get; init; }
    public required string ContractVersion { get; init; }
    public DateTimeOffset? Timestamp { get; init; }
    public IReadOnlyList<ProviderHealth> Providers { get; init; } = Array.Empty<ProviderHealth>();
    public IReadOnlyDictionary<string, JsonElement> Details { get; init; } =
        new Dictionary<string, JsonElement>();
}

/// <summary>Health of one provider, as reported by the aggregate health endpoint.</summary>
public sealed record ProviderHealth
{
    public required string ProviderId { get; init; }
    public required string DisplayName { get; init; }
    public required ProviderStatus Status { get; init; }
    public required HealthReport Health { get; init; }
}

/// <summary>One health check result.</summary>
public sealed record HealthReport
{
    public required HealthStatus Status { get; init; }
    public string? Message { get; init; }
    public double? LatencyMs { get; init; }
    public DateTimeOffset? CheckedAt { get; init; }
    public IReadOnlyDictionary<string, JsonElement> Details { get; init; } =
        new Dictionary<string, JsonElement>();
}

/// <summary>A provider registered with the inference service.</summary>
public sealed record ProviderDescriptor
{
    public required string ProviderId { get; init; }
    public required string DisplayName { get; init; }
    public required string Version { get; init; }
    public required string Transport { get; init; }

    /// <summary>Explicit deployment posture, not guessed from a URL.</summary>
    public Locality Locality { get; init; } = Locality.Unknown;

    public required ProviderStatus Status { get; init; }
    public string? Description { get; init; }
    public required ProviderCapabilities Capabilities { get; init; }
    public HealthReport? Health { get; init; }
    public ResourceSnapshot? Resources { get; init; }
    public IReadOnlyDictionary<string, JsonElement> Metadata { get; init; } =
        new Dictionary<string, JsonElement>();
}

/// <summary>Provider-agnostic model load options; providers ignore what they cannot honour.</summary>
public sealed record ModelLoadOptions
{
    public string? Device { get; init; }
    public string? Dtype { get; init; }
    public int? MaxSequenceLength { get; init; }
    public string? Quantization { get; init; }
    public IReadOnlyDictionary<string, JsonElement> Extra { get; init; } =
        new Dictionary<string, JsonElement>();
}

/// <summary>What a provider can do in principle, plus its integration traits.</summary>
public sealed record ProviderCapabilities
{
    /// <summary>Open string set: identifiers unknown to this client are preserved.</summary>
    public IReadOnlyList<string> Values { get; init; } = Array.Empty<string>();
    public bool DiscoversModels { get; init; }
    public bool ReportsHardware { get; init; }
    public bool ManagesModelLifecycle { get; init; }
    public int MaxConcurrency { get; init; }
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
}

/// <summary>Metadata and capabilities for one model as exposed by one provider.</summary>
public sealed record ModelDescriptor
{
    public required string ModelId { get; init; }
    public required string ProviderId { get; init; }
    /// <summary>Provider-unique reference: <c>provider_id:model_id</c>.</summary>
    public required string QualifiedId { get; init; }
    public string? DisplayName { get; init; }
    public string? Family { get; init; }
    public required ModelState State { get; init; }
    public required ModelCapabilities Capabilities { get; init; }
    public long? ContextWindow { get; init; }
    public long? MaxOutputTokens { get; init; }
    public long? ParameterCount { get; init; }
    public string? Quantization { get; init; }
    public string? Format { get; init; }
    public long? SizeBytes { get; init; }
    public long? MemoryRequirementBytes { get; init; }
    public IReadOnlyDictionary<string, JsonElement> Metadata { get; init; } =
        new Dictionary<string, JsonElement>();
}

/// <summary>What one specific model can do, plus its input and output modalities.</summary>
public sealed record ModelCapabilities
{
    /// <summary>Open string set: identifiers unknown to this client are preserved.</summary>
    public IReadOnlyList<string> Values { get; init; } = Array.Empty<string>();
    public IReadOnlyList<Modality> InputModalities { get; init; } = Array.Empty<Modality>();
    public IReadOnlyList<Modality> OutputModalities { get; init; } = Array.Empty<Modality>();
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
}

/// <summary>Hardware as reported by a provider, when it can know it.</summary>
/// <remarks>
/// Treat this as a provider claim, not as authoritative inventory: real engine
/// tests have produced inconsistent GPU and VRAM numbers.
/// </remarks>
public sealed record ResourceSnapshot
{
    public long? CpuCount { get; init; }
    public long? SystemMemoryTotalBytes { get; init; }
    public long? SystemMemoryAvailableBytes { get; init; }
    public long? DiskFreeBytes { get; init; }
    public IReadOnlyList<AcceleratorSnapshot> Accelerators { get; init; } =
        Array.Empty<AcceleratorSnapshot>();
    public DateTimeOffset? CapturedAt { get; init; }
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
}

/// <summary>One accelerator as reported by a provider.</summary>
public sealed record AcceleratorSnapshot
{
    public required string Kind { get; init; }
    public string? Name { get; init; }
    public long? DeviceIndex { get; init; }
    public long? MemoryTotalBytes { get; init; }
    public long? MemoryAvailableBytes { get; init; }
}

/// <summary>Capabilities actually available across all registered providers.</summary>
public sealed record CapabilityReport
{
    /// <summary>Open string set of capability identifiers.</summary>
    public IReadOnlyList<string> Capabilities { get; init; } = Array.Empty<string>();
    public IReadOnlyList<ProviderCapabilitySummary> Providers { get; init; } =
        Array.Empty<ProviderCapabilitySummary>();
    public IReadOnlyList<ModelCapabilitySummary> Models { get; init; } =
        Array.Empty<ModelCapabilitySummary>();
    /// <summary>Media engines this build ships, including optional ones it cannot run.</summary>
    public IReadOnlyList<MediaEngineAvailability> MediaEngines { get; init; } =
        Array.Empty<MediaEngineAvailability>();
}

/// <summary>One media engine this build ships, and why an optional one is absent.</summary>
public sealed record MediaEngineAvailability
{
    public required string EngineId { get; init; }
    public bool Available { get; init; }
    /// <summary>The availability probe's own text when the engine cannot run.</summary>
    public string? Reason { get; init; }
}

/// <summary>Per-provider entry of a capability report.</summary>
public sealed record ProviderCapabilitySummary
{
    public required string ProviderId { get; init; }
    public required ProviderCapabilities Capabilities { get; init; }
    public int ModelCount { get; init; }
}

/// <summary>Per-model entry of a capability report.</summary>
public sealed record ModelCapabilitySummary
{
    public required string ProviderId { get; init; }
    public required string ModelId { get; init; }
    public required ModelCapabilities Capabilities { get; init; }
}
