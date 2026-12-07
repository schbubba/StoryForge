namespace InferencePlatform.Contracts.Models;

/// <summary>What a media request asks the service's engine to produce.</summary>
public enum MediaModality
{
    Image,
    Speech,
    Music,
    SoundEffect,
    Video,
}

/// <summary>Terminal state of one media generation.</summary>
public enum MediaGenerationStatus
{
    Succeeded,
    Failed,
}

/// <summary>Where a media engine runs.</summary>
public enum MediaExecution
{
    Local,
    Hosted,
}

/// <summary>One immutable artifact version the engine may read.</summary>
public sealed record MediaGenerationInput
{
    public required string ArtifactId { get; init; }

    public required int Version { get; init; }

    public required string ArtifactType { get; init; }

    public required string ContentHash { get; init; }
}

/// <summary>
/// One media generation request. Prompt, dimensions, duration and voice are
/// creative inputs; engine selection and generation happen in the service.
/// </summary>
public sealed record MediaGenerationRequest
{
    public required MediaModality Modality { get; init; }

    public required string Prompt { get; init; }

    /// <summary>Exact line to speak for the speech modality.</summary>
    public string? Text { get; init; }

    public required IReadOnlyList<MediaGenerationInput> Inputs { get; init; }

    public string? Engine { get; init; }

    public int Seed { get; init; }

    public double? DurationSeconds { get; init; }

    public int? Width { get; init; }

    public int? Height { get; init; }

    public int? SampleRateHz { get; init; }

    public string? VoiceId { get; init; }

    public string? Style { get; init; }

    public IReadOnlyDictionary<string, string> Parameters { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>One generated file, carried as bytes for the orchestrator to store.</summary>
public sealed record GeneratedMediaAsset
{
    /// <summary>Graph artifact type: <c>image</c>, <c>audio</c> or <c>video</c>.</summary>
    public required string ArtifactType { get; init; }

    public required string MediaType { get; init; }

    public required string FileName { get; init; }

    public required byte[] Content { get; init; }

    public double? DurationSeconds { get; init; }

    public int? Width { get; init; }

    public int? Height { get; init; }
}

/// <summary>Everything needed to reproduce or audit one generated asset.</summary>
public sealed record MediaGenerationProvenance
{
    public required string EngineId { get; init; }

    public required string EngineVersion { get; init; }

    public required string ModelId { get; init; }

    /// <summary>Licence the output is distributed under.</summary>
    public required string Licence { get; init; }

    public string? Attribution { get; init; }

    public required MediaExecution Execution { get; init; }

    public required int Seed { get; init; }

    public required IReadOnlyDictionary<string, string> Parameters { get; init; }

    public required IReadOnlyList<MediaGenerationInput> Inputs { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    public required DateTimeOffset CompletedAt { get; init; }
}

/// <summary>A complete media generation result with the exact input versions.</summary>
public sealed record MediaGenerationResult
{
    public required string RequestId { get; init; }

    public required MediaGenerationStatus Status { get; init; }

    public required MediaModality Modality { get; init; }

    public required IReadOnlyList<GeneratedMediaAsset> Artifacts { get; init; }

    public required MediaGenerationProvenance Provenance { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required string ContractVersion { get; init; }
}
