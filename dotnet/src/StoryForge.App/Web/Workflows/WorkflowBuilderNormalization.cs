using StoryForge.Core.Workflows;

namespace StoryForge.App.Web.Workflows;

/// <summary>Normalizes builder DTO content before it is stored in a draft.</summary>
internal static class WorkflowBuilderNormalization
{
    internal static List<WorkflowInputDto> NormalizeInputs(
        IReadOnlyList<WorkflowInputDto>? inputs) =>
        (inputs ?? [])
            .Where(input => input is not null)
            .Select(input => new WorkflowInputDto(
                input.Name?.Trim() ?? string.Empty,
                input.Model?.Trim() ?? string.Empty,
                input.Required,
                NullIfBlank(input.Description)))
            .ToList();

    internal static List<WorkflowOutputDto> NormalizeOutputs(
        IReadOnlyList<WorkflowOutputDto>? outputs) =>
        (outputs ?? [])
            .Where(output => output is not null)
            .Select(output => new WorkflowOutputDto(
                output.Name?.Trim() ?? string.Empty,
                output.Model?.Trim() ?? string.Empty,
                output.From?.Trim() ?? string.Empty))
            .ToList();

    internal static List<WorkflowModelDto> NormalizeModels(
        IReadOnlyList<WorkflowModelDto>? models) =>
        (models ?? [])
            .Where(model => model is not null)
            .Select(model =>
            {
                var id = model.Id?.Trim() ?? string.Empty;
                var path = model.Path?.Trim() ?? string.Empty;
                if (path.Length == 0 && WorkflowContractRules.IsSlug(id))
                {
                    path = $"models/{id}.yaml";
                }

                return new WorkflowModelDto(
                    id,
                    model.Name?.Trim() ?? string.Empty,
                    model.Version?.Trim() ?? string.Empty,
                    model.Kind?.Trim().ToLowerInvariant() ?? string.Empty,
                    model.Description?.Trim() ?? string.Empty,
                    path,
                    (model.Fields ?? [])
                        .Where(field => field is not null)
                        .Select(field => new WorkflowModelFieldDto(
                            field.Name?.Trim() ?? string.Empty,
                            field.Type?.Trim().ToLowerInvariant() ?? string.Empty,
                            field.Required,
                            NullIfBlank(field.Description),
                            NullIfBlank(field.Model),
                            field.Items is null
                                ? null
                                : new WorkflowModelArrayItemDto(
                                    field.Items.Type?.Trim().ToLowerInvariant() ?? string.Empty,
                                    NullIfBlank(field.Items.Model)),
                            CopyDictionary(field.Constraints)))
                        .ToList());
            })
            .ToList();

    internal static List<WorkflowStepDto> NormalizeSteps(
        IReadOnlyList<WorkflowStepDto>? steps) =>
        (steps ?? [])
            .Where(step => step is not null)
            .Select(step => new WorkflowStepDto(
                step.Id?.Trim() ?? string.Empty,
                step.Type?.Trim() ?? string.Empty,
                step.Version?.Trim() ?? string.Empty,
                step.Description?.Trim() ?? string.Empty,
                CopyDictionary(step.Metadata),
                CopyDictionary(step.Configuration),
                (step.Inputs ?? [])
                    .Where(input => input is not null)
                    .Select(input => new WorkflowStepInputDto(
                        input.Name?.Trim() ?? string.Empty,
                        NullIfBlank(input.Model),
                        NullIfBlank(input.From)))
                    .ToList(),
                (step.Outputs ?? [])
                    .Where(output => output is not null)
                    .Select(output => new WorkflowStepOutputDto(
                        output.Name?.Trim() ?? string.Empty,
                        output.Model?.Trim() ?? string.Empty))
                    .ToList(),
                (step.DependsOn ?? [])
                    .Where(dependency => !string.IsNullOrWhiteSpace(dependency))
                    .Select(dependency => dependency.Trim())
                    .Distinct(StringComparer.Ordinal)
                    .ToList(),
                NullIfBlank(step.When),
                NullIfBlank(step.ServiceKind),
                NullIfBlank(step.Operation)))
            .ToList();

    internal static Dictionary<string, string> CopyDictionary(
        IReadOnlyDictionary<string, string>? source)
    {
        var copy = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in source ?? new Dictionary<string, string>())
        {
            copy[pair.Key] = pair.Value ?? string.Empty;
        }

        return copy;
    }

    internal static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
