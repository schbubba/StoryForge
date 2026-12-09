using System.Text.Json;
using InferencePlatform.Contracts;
using InferencePlatform.Contracts.Models;
using G = InferencePlatform.Generated.Models;

namespace InferencePlatform.Client.Internal;

/// <summary>
/// The single boundary between application-facing contracts and generated wire
/// models. Generated types never appear in the public API.
/// </summary>
internal static class WireMapper
{
    public static G.LoadModelOptions ToWire(ModelLoadOptions? options)
    {
        options ??= new ModelLoadOptions();
        return new G.LoadModelOptions
        {
            Device = options.Device,
            Dtype = options.Dtype,
            MaxSequenceLength = options.MaxSequenceLength,
            Quantization = options.Quantization,
            Extra = options.Extra.Count == 0
                ? null
                : new G.LoadModelOptions_extra
                {
                    AdditionalData = options.Extra.ToDictionary(
                        pair => pair.Key,
                        pair => (object?)JsonSerializer.Deserialize<object>(
                            pair.Value.GetRawText()) ?? pair.Value.GetRawText()),
                },
        };
    }

    public static G.InferenceRequest ToWire(InferenceRequest request)
    {
        return new G.InferenceRequest
        {
            Messages = request.Messages.Select(ToWire).ToList(),
            Model = request.Model,
            Provider = request.Provider,
            Parameters = ToWire(request.Parameters),
            Selection = request.Selection is null ? null : ToWire(request.Selection),
            Extensions = request.Extensions is null
                ? null
                : new G.RequestExtensions { TraceId = request.Extensions.TraceId },
            RequestId = request.RequestId,
        };
    }

    private static G.ChatMessage ToWire(ChatMessage message)
    {
        return new G.ChatMessage
        {
            Role = WireEnums.ToWire(message.Role),
            Content = message.Content,
            Name = message.Name,
            ToolCallId = message.ToolCallId,
            ToolCalls = message.ToolCalls.Select(ToWire).ToList(),
        };
    }

    private static G.ToolCall ToWire(ToolCall call)
    {
        var wire = new G.ToolCall
        {
            Id = call.Id,
            Name = call.Name,
            RawArguments = call.RawArguments,
        };
        if (call.Arguments is not null)
        {
            var arguments = new G.ToolCall_arguments();
            UntypedJson.FillObject(arguments.AdditionalData, call.Arguments, "tool_call.arguments");
            wire.Arguments = arguments;
        }

        return wire;
    }

    private static G.GenerationParameters ToWire(GenerationParameters parameters)
    {
        var wire = new G.GenerationParameters
        {
            Temperature = parameters.Temperature,
            TopP = parameters.TopP,
            TopK = parameters.TopK,
            MaxTokens = parameters.MaxTokens,
            Stop = parameters.Stop.ToList(),
            Seed = parameters.Seed,
            PresencePenalty = parameters.PresencePenalty,
            FrequencyPenalty = parameters.FrequencyPenalty,
            ToolChoice = WireEnums.ToWire(parameters.ToolChoice),
            Tools = parameters.Tools.Select(ToWire).ToList(),
            IncludeReasoning = parameters.IncludeReasoning,
            IncludeLogprobs = parameters.IncludeLogprobs,
            TopLogprobs = parameters.TopLogprobs,
        };

        if (parameters.ResponseFormat is { } format)
        {
            var responseFormat = new G.ResponseFormat { Type = WireEnums.ToWire(format.Type) };
            if (format.JsonSchema is not null)
            {
                var schema = new G.ResponseFormat_json_schema();
                UntypedJson.FillObject(schema.AdditionalData, format.JsonSchema, "response_format.json_schema");
                responseFormat.JsonSchema = schema;
            }

            wire.ResponseFormat = responseFormat;
        }

        return wire;
    }

    private static G.ToolDefinition ToWire(ToolDefinition tool)
    {
        var wire = new G.ToolDefinition { Name = tool.Name, Description = tool.Description };
        if (tool.Parameters is not null)
        {
            var parameters = new G.ToolDefinition_parameters();
            UntypedJson.FillObject(parameters.AdditionalData, tool.Parameters, "tool.parameters");
            wire.Parameters = parameters;
        }

        return wire;
    }

    private static G.ModelSelectionCriteria ToWire(ModelSelectionCriteria selection)
    {
        return new G.ModelSelectionCriteria
        {
            RequiredCapabilities = Map(selection.RequiredCapabilities, capability => (G.Capability?)WireEnums.ToWire(capability)).ToList(),
            MinContextWindow = selection.MinContextWindow,
            PreferredModels = selection.PreferredModels.ToList(),
            PreferredProviders = selection.PreferredProviders.ToList(),
            PreferredLocality = selection.PreferredLocality is null
                ? null
                : WireEnums.ToWire(selection.PreferredLocality.Value),
            RequiredLocality = selection.RequiredLocality is null
                ? null
                : WireEnums.ToWire(selection.RequiredLocality.Value),
            RequireProviderAvailability = selection.RequireProviderAvailability,
            RequireHardwareFit = selection.RequireHardwareFit,
            MaxModelSizeBytes = selection.MaxModelSizeBytes,
            AllowLoading = selection.AllowLoading,
            Objective = WireEnums.ToWire(selection.Objective),
            ModelScores = ToWireScores(selection.ModelScores),
            MinQualityScore = selection.MinQualityScore,
        };
    }

    private static G.ModelSelectionCriteria_model_scores? ToWireScores(
        IReadOnlyDictionary<string, ModelScore> scores)
    {
        if (scores.Count == 0)
        {
            return null;
        }

        var model = new G.ModelSelectionCriteria_model_scores();
        UntypedJson.FillObject(
            model.AdditionalData,
            JsonSerializer.SerializeToElement(
                scores,
                new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
                }),
            "model_scores");
        return model;
    }

    public static IReadOnlyList<ProviderDescriptor> ToContract(G.ProviderListResponse list) =>
        Map(list.Providers, item => ToContract(item));

    public static IReadOnlyList<ModelDescriptor> ToContract(G.ModelListResponse list) =>
        Map(list.Models, item => ToContract(item));

    public static ProviderDescriptor ToContract(G.ProviderInfo info)
    {
        return new ProviderDescriptor
        {
            ProviderId = Required(info.ProviderId, "provider_id"),
            DisplayName = Required(info.DisplayName, "display_name"),
            Version = info.Version ?? "unknown",
            Transport = info.Transport ?? "unknown",
            Locality = WireEnums.ToContract(info.Locality),
            Status = WireEnums.ToContract(info.Status),
            Description = info.Description,
            Capabilities = ToContract(info.Capabilities),
            Health = info.Health is null ? null : ToContract(info.Health),
            Resources = info.Resources is null ? null : ToContract(info.Resources),
            Metadata = UntypedJson.ToDetails(info.Metadata?.AdditionalData),
        };
    }

    public static ProviderCapabilities ToContract(G.ProviderCapabilities? capabilities)
    {
        return new ProviderCapabilities
        {
            Values = Copy(capabilities?.Values),
            DiscoversModels = capabilities?.DiscoversModels ?? false,
            ReportsHardware = capabilities?.ReportsHardware ?? false,
            ManagesModelLifecycle = capabilities?.ManagesModelLifecycle ?? false,
            MaxConcurrency = capabilities?.MaxConcurrency ?? 1,
            Notes = Copy(capabilities?.Notes),
        };
    }

    public static ModelDescriptor ToContract(G.ModelInfo info)
    {
        return new ModelDescriptor
        {
            ModelId = Required(info.ModelId, "model_id"),
            ProviderId = Required(info.ProviderId, "provider_id"),
            QualifiedId = Required(info.QualifiedId, "qualified_id"),
            DisplayName = info.DisplayName,
            Family = info.Family,
            State = WireEnums.ToContract(info.State),
            Capabilities = ToContract(info.Capabilities),
            ContextWindow = info.ContextWindow,
            MaxOutputTokens = info.MaxOutputTokens,
            ParameterCount = info.ParameterCount,
            Quantization = info.Quantization,
            Format = info.Format,
            SizeBytes = info.SizeBytes,
            MemoryRequirementBytes = info.MemoryRequirementBytes,
            Metadata = UntypedJson.ToDetails(info.Metadata?.AdditionalData),
        };
    }

    public static ModelCapabilities ToContract(G.ModelCapabilities? capabilities)
    {
        return new ModelCapabilities
        {
            Values = Copy(capabilities?.Values),
            InputModalities = Map(capabilities?.InputModalities, item => WireEnums.ToContract(item)),
            OutputModalities = Map(capabilities?.OutputModalities, item => WireEnums.ToContract(item)),
            Notes = Copy(capabilities?.Notes),
        };
    }

    public static HealthReport ToContract(G.HealthReport report)
    {
        return new HealthReport
        {
            Status = WireEnums.ToContract(report.Status),
            Message = report.Message,
            LatencyMs = report.LatencyMs,
            CheckedAt = report.CheckedAt,
            Details = UntypedJson.ToDetails(report.Details?.AdditionalData),
        };
    }

    public static ResourceSnapshot ToContract(G.ResourceInfo resources)
    {
        return new ResourceSnapshot
        {
            CpuCount = resources.CpuCount,
            SystemMemoryTotalBytes = resources.SystemMemoryTotalBytes,
            SystemMemoryAvailableBytes = resources.SystemMemoryAvailableBytes,
            DiskFreeBytes = resources.DiskFreeBytes,
            Accelerators = Map(resources.Accelerators, item => ToContract(item)),
            CapturedAt = resources.CapturedAt,
            Notes = Copy(resources.Notes),
        };
    }

    private static AcceleratorSnapshot ToContract(G.AcceleratorInfo accelerator)
    {
        return new AcceleratorSnapshot
        {
            Kind = Required(accelerator.Kind, "accelerator.kind"),
            Name = accelerator.Name,
            DeviceIndex = accelerator.DeviceIndex,
            MemoryTotalBytes = accelerator.MemoryTotalBytes,
            MemoryAvailableBytes = accelerator.MemoryAvailableBytes,
        };
    }

    public static ServiceHealth ToContract(G.ServiceHealthResponse health)
    {
        return new ServiceHealth
        {
            Status = WireEnums.ToContract(health.Status),
            Service = Required(health.Service, "service"),
            Version = Required(health.Version, "version"),
            ContractVersion = health.ContractVersion ?? InferenceContract.Version,
            Timestamp = health.Timestamp,
            Providers = Map(health.Providers, item => ToContract(item)),
            Details = UntypedJson.ToDetails(health.Details?.AdditionalData),
        };
    }

    private static ProviderHealth ToContract(G.ProviderHealthEntry entry)
    {
        return new ProviderHealth
        {
            ProviderId = Required(entry.ProviderId, "provider_id"),
            DisplayName = Required(entry.DisplayName, "display_name"),
            Status = WireEnums.ToContract(entry.Status),
            Health = entry.Health is null
                ? new HealthReport { Status = HealthStatus.Unknown }
                : ToContract(entry.Health),
        };
    }

    public static CapabilityReport ToContract(G.CapabilityReport report)
    {
        return new CapabilityReport
        {
            Capabilities = Copy(report.Capabilities),
            Providers = Map(report.Providers, provider => new ProviderCapabilitySummary
            {
                ProviderId = Required(provider.ProviderId, "provider_id"),
                Capabilities = ToContract(provider.Capabilities),
                ModelCount = provider.ModelCount ?? 0,
            }),
            Models = Map(report.Models, model => new ModelCapabilitySummary
            {
                ProviderId = Required(model.ProviderId, "provider_id"),
                ModelId = Required(model.ModelId, "model_id"),
                Capabilities = ToContract(model.Capabilities),
            }),
            MediaEngines = Map(report.MediaEngines, engine => new MediaEngineAvailability
            {
                EngineId = Required(engine.EngineId, "engine_id"),
                // The contract makes this required, so a silent false would read
                // as "unavailable" instead of a malformed response.
                Available = engine.Available
                    ?? throw new InferenceServiceException(
                        "The capabilities response is missing 'available' for a media engine."),
                Reason = engine.Reason,
            }),
        };
    }

    public static InferenceResult ToContract(G.InferenceResponse response)
    {
        return new InferenceResult
        {
            RequestId = Required(response.RequestId, "request_id"),
            ProviderId = Required(response.ProviderId, "provider_id"),
            ModelId = Required(response.ModelId, "model_id"),
            Output = ToContract(response.Output),
            FinishReason = WireEnums.ToContract(response.FinishReason),
            Usage = ToContract(response.Usage),
            LatencyMs = response.LatencyMs,
            CreatedAt = response.CreatedAt,
            ContractVersion = response.ContractVersion ?? InferenceContract.Version,
            Metadata = UntypedJson.ToDetails(response.Metadata?.AdditionalData),
        };
    }

    private static InferenceOutput ToContract(G.InferenceOutput? output)
    {
        if (output is null)
        {
            throw new InferenceServiceException("The inference response is missing its 'output' object.");
        }

        return new InferenceOutput
        {
            Text = output.Text ?? string.Empty,
            Structured = output.Structured is null
                ? null
                : ToJsonObject(UntypedJson.ToDetails(output.Structured.AdditionalData)),
            ToolCalls = Map(output.ToolCalls, item => ToContract(item)),
            Reasoning = output.Reasoning,
            Logprobs = output.Logprobs is null
                ? null
                : MapLogprobs(output.Logprobs),
        };
    }

    private static IReadOnlyList<TokenLogprob> MapLogprobs(
        IEnumerable<G.TokenLogprob> entries) =>
        Map(entries, entry => new TokenLogprob
        {
            Token = entry.Token ?? string.Empty,
            Logprob = entry.Logprob ?? 0,
            TopLogprobs = Map(entry.TopLogprobs, alternative => new TokenAlternative
            {
                Token = alternative.Token ?? string.Empty,
                Logprob = alternative.Logprob ?? 0,
            }),
        });

    private static ToolCall ToContract(G.ToolCall call)
    {
        var details = UntypedJson.ToDetails(call.Arguments?.AdditionalData);
        return new ToolCall
        {
            Id = Required(call.Id, "tool_call.id"),
            Name = Required(call.Name, "tool_call.name"),
            Arguments = details.Count == 0 ? null : ToJsonObject(details),
            RawArguments = call.RawArguments,
        };
    }

    public static TokenUsage ToContract(G.Usage? usage)
    {
        return new TokenUsage
        {
            PromptTokens = usage?.PromptTokens ?? 0,
            CompletionTokens = usage?.CompletionTokens ?? 0,
            TotalTokens = usage?.TotalTokens ?? 0,
            EstimatedCostUsd = usage?.EstimatedCostUsd,
            PricingModel = usage?.PricingModel,
        };
    }

    public static ServiceError ToContract(G.ErrorDetail detail)
    {
        return new ServiceError
        {
            Code = Required(detail.Code, "error.code"),
            Message = Required(detail.Message, "error.message"),
            ProviderId = detail.ProviderId,
            ModelId = detail.ModelId,
            Retryable = detail.Retryable ?? false,
            Details = UntypedJson.ToDetails(detail.Details?.AdditionalData),
        };
    }

    public static G.MediaRequest ToWire(MediaGenerationRequest request)
    {
        var wire = new G.MediaRequest
        {
            Modality = WireEnums.ToWire(request.Modality),
            Prompt = request.Prompt,
            Text = request.Text,
            Inputs = request.Inputs.Select(ToWire).ToList(),
            Engine = request.Engine,
            Seed = request.Seed,
            DurationSeconds = request.DurationSeconds,
            Width = request.Width,
            Height = request.Height,
            SampleRateHz = request.SampleRateHz,
            VoiceId = request.VoiceId,
            Style = request.Style,
        };
        if (request.Parameters.Count > 0)
        {
            var parameters = new G.MediaRequest_parameters();
            foreach (var pair in request.Parameters)
            {
                parameters.AdditionalData[pair.Key] = pair.Value;
            }

            wire.Parameters = parameters;
        }

        return wire;
    }

    private static G.MediaInput ToWire(MediaGenerationInput input) => new()
    {
        ArtifactId = input.ArtifactId,
        Version = input.Version,
        ArtifactType = input.ArtifactType,
        ContentHash = input.ContentHash,
    };

    public static MediaGenerationResult ToContract(G.MediaResponse response)
    {
        var provenance = response.Provenance ?? throw new InferenceServiceException(
            "The media response is missing its 'provenance' object.");
        if (response.Artifacts is null || response.Artifacts.Count == 0)
        {
            throw new InferenceServiceException(
                "The media response is missing its 'artifacts' array.");
        }

        return new MediaGenerationResult
        {
            RequestId = Required(response.RequestId, "request_id"),
            Status = WireEnums.ToContract(response.Status),
            Modality = WireEnums.ToContract(response.Modality),
            Artifacts = Map(response.Artifacts, item => ToContract(item)),
            Provenance = new MediaGenerationProvenance
            {
                EngineId = Required(provenance.EngineId, "provenance.engine_id"),
                EngineVersion = Required(
                    provenance.EngineVersion, "provenance.engine_version"),
                ModelId = Required(provenance.ModelId, "provenance.model_id"),
                Licence = Required(provenance.Licence, "provenance.licence"),
                Attribution = provenance.Attribution,
                Execution = WireEnums.ToContract(provenance.Execution),
                Seed = provenance.Seed ?? 0,
                Parameters = provenance.Parameters?.AdditionalData is { } values
                    ? values.ToDictionary(
                        pair => pair.Key,
                        pair => pair.Value?.ToString() ?? string.Empty)
                    : new Dictionary<string, string>(StringComparer.Ordinal),
                Inputs = Map(provenance.Inputs, item => ToContract(item)),
                StartedAt = provenance.StartedAt ?? throw new InferenceServiceException(
                    "The media response is missing 'provenance.started_at'."),
                CompletedAt = provenance.CompletedAt ?? throw new InferenceServiceException(
                    "The media response is missing 'provenance.completed_at'."),
            },
            CreatedAt = response.CreatedAt ?? throw new InferenceServiceException(
                "The media response is missing 'created_at'."),
            ContractVersion = response.ContractVersion ?? InferenceContract.Version,
        };
    }

    private static MediaGenerationInput ToContract(G.MediaInput input) => new()
    {
        ArtifactId = Required(input.ArtifactId, "input.artifact_id"),
        Version = input.Version ?? throw new InferenceServiceException(
            "The media response input is missing 'version'."),
        ArtifactType = Required(input.ArtifactType, "input.artifact_type"),
        ContentHash = Required(input.ContentHash, "input.content_hash"),
    };

    private static GeneratedMediaAsset ToContract(G.MediaArtifact artifact)
    {
        var encoded = Required(artifact.ContentBase64, "artifact.content_base64");
        byte[] content;
        try
        {
            content = Convert.FromBase64String(encoded);
        }
        catch (FormatException exception)
        {
            throw new InferenceServiceException(
                "The media response contains an artifact whose 'content_base64' is not valid base64.",
                innerException: exception);
        }

        if ((artifact.ByteLength ?? content.Length) != content.Length)
        {
            throw new InferenceServiceException(
                $"The media response declares {artifact.ByteLength} bytes but carries "
                + $"{content.Length}.");
        }

        return new GeneratedMediaAsset
        {
            ArtifactType = artifact.ArtifactType switch
            {
                G.MediaArtifactType.Image => "image",
                G.MediaArtifactType.Audio => "audio",
                G.MediaArtifactType.Video => "video",
                _ => throw new InferenceServiceException(
                    "The media response contains an unknown artifact_type."),
            },
            MediaType = Required(artifact.MediaType, "artifact.media_type"),
            FileName = Required(artifact.FileName, "artifact.file_name"),
            Content = content,
            DurationSeconds = artifact.DurationSeconds,
            Width = artifact.Width,
            Height = artifact.Height,
        };
    }

    private static IReadOnlyList<TTarget> Map<TSource, TTarget>(
        IEnumerable<TSource>? source,
        Func<TSource, TTarget> map) =>
        source?.Select(map).ToList() ?? (IReadOnlyList<TTarget>)Array.Empty<TTarget>();

    private static IReadOnlyList<T> Copy<T>(IEnumerable<T>? source) =>
        source?.ToList() ?? (IReadOnlyList<T>)Array.Empty<T>();

    private static JsonElement ToJsonObject(IReadOnlyDictionary<string, JsonElement> properties) =>
        JsonSerializer.SerializeToElement(properties);

    private static T Required<T>(T? value, string field) where T : class
    {
        return value ?? throw new InferenceServiceException(
            $"The inference service response is missing required field '{field}'.");
    }

    private static string Required(string? value, string field)
    {
        return string.IsNullOrEmpty(value)
            ? throw new InferenceServiceException(
                $"The inference service response is missing required field '{field}'.")
            : value;
    }
}
