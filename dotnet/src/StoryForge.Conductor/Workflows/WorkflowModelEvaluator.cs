using System.Text.Json.Nodes;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Workflows;

namespace StoryForge.Conductor.Workflows;

/// <summary>
/// Runs package-model validation for a model-mode evaluate step. It returns
/// the same evaluation result shape as the runtime's deterministic evaluate
/// step, so the conductor's existing retry and feedback path handles both.
/// </summary>
public static class WorkflowModelEvaluator
{
    public static bool IsModelValidationStep(WorkflowStepDefinition step) =>
        string.Equals(step.TypeId, "evaluate", StringComparison.Ordinal)
        && string.Equals(step.TypeVersion, "1.0.0", StringComparison.Ordinal)
        && step.Configuration.TryGetValue("model", out var model)
        && !string.IsNullOrWhiteSpace(model);

    public static bool ConsumesConnection(
        WorkflowStepDefinition step,
        string connection)
    {
        return IsModelValidationStep(step)
            && step.Inputs.Any(input =>
                string.Equals(input.From, connection, StringComparison.Ordinal));
    }

    public static WorkflowStepResponse Evaluate(
        WorkflowPackage package,
        WorkflowStepDefinition step,
        WorkflowStepRequest request)
    {
        var modelPath = step.Configuration["model"].Trim();
        var models = package.Models.ToDictionary(model => model.SourcePath, StringComparer.Ordinal);
        if (!models.TryGetValue(modelPath, out var model))
        {
            return new WorkflowStepResponse(
                WorkflowRunStatuses.Failed,
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal),
                [$"Step '{step.Id}' validation model '{modelPath}' was not found."]);
        }

        var source = request.Inputs.TryGetValue("source", out var value) ? value : null;
        var errors = WorkflowValueValidator.ValidateDetailed(model, source, models);
        if (errors.Count == 0)
        {
            return new WorkflowStepResponse(
                WorkflowRunStatuses.Succeeded,
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal),
                [],
                Evaluation: new WorkflowEvaluationResult(
                    "model",
                    true,
                    "All model validation checks passed.",
                    []));
        }

        var conditions = new List<WorkflowEvaluationConditionResult>();
        for (var index = 0; index < errors.Count; index++)
        {
            var error = errors[index];
            var field = string.IsNullOrEmpty(error.Path) ? "source" : error.Path;
            if (field.Length > 256)
            {
                field = field[..256];
            }

            var explanation = error.Message.Length > 2000
                ? error.Message[..1997] + "..."
                : error.Message;
            var expected = error.Rule.Length > 2000
                ? error.Rule[..1997] + "..."
                : error.Rule;
            JsonNode? actual = null;
            if (string.IsNullOrEmpty(error.Path))
            {
                actual = source?.DeepClone();
            }
            else if (TryReadPath(source, error.Path, out var read))
            {
                actual = read?.DeepClone();
            }

            conditions.Add(new WorkflowEvaluationConditionResult(
                $"validation-{index + 1}",
                field,
                "model",
                JsonValue.Create(expected),
                actual,
                false,
                explanation));
        }

        var summary = $"{conditions.Count} model validation error(s): "
            + string.Join("; ", conditions.Select(condition => condition.Explanation));
        if (summary.Length > 65536)
        {
            summary = summary[..65533] + "...";
        }

        return new WorkflowStepResponse(
            WorkflowRunStatuses.Succeeded,
            new Dictionary<string, JsonNode?>(StringComparer.Ordinal),
            [],
            Evaluation: new WorkflowEvaluationResult("model", false, summary, conditions));
    }

    private static bool TryReadPath(JsonNode? source, string path, out JsonNode? value)
    {
        value = source;
        var index = 0;
        while (index < path.Length)
        {
            if (path[index] == '.')
            {
                index++;
                continue;
            }

            if (path[index] == '[')
            {
                var close = path.IndexOf(']', index);
                if (close < 0
                    || value is not JsonArray array
                    || !int.TryParse(
                        path.AsSpan(index + 1, close - index - 1),
                        out var position)
                    || position < 0
                    || position >= array.Count)
                {
                    value = null;
                    return false;
                }

                value = array[position];
                index = close + 1;
                continue;
            }

            var next = path.IndexOfAny(['.', '['], index);
            var segment = next < 0 ? path[index..] : path[index..next];
            if (value is not JsonObject obj || !obj.TryGetPropertyValue(segment, out value))
            {
                value = null;
                return false;
            }

            index = next < 0 ? path.Length : next;
        }

        return true;
    }
}
