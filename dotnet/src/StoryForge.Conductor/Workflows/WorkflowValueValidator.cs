using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using StoryForge.Core.Workflows;

namespace StoryForge.Conductor.Workflows;

/// <summary>Checks one runtime value against a package data model.</summary>
public static class WorkflowValueValidator
{
    public static IReadOnlyList<string> Validate(
        WorkflowModelDefinition model,
        JsonNode? value,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath)
    {
        var errors = new List<string>();
        ValidateModel(model, value, modelsByPath, string.Empty, errors, new HashSet<string>(StringComparer.Ordinal));
        return errors;
    }

    private static void ValidateModel(
        WorkflowModelDefinition model,
        JsonNode? value,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        string path,
        List<string> errors,
        HashSet<string> visiting)
    {
        if (!visiting.Add(model.SourcePath))
        {
            errors.Add($"{Label(path)} has a recursive model reference.");
            return;
        }

        try
        {
            switch (model.Kind)
            {
                case WorkflowDataKind.Text:
                    if (value is not JsonValue text || !text.TryGetValue<string>(out _))
                    {
                        errors.Add($"{Label(path)} must be text.");
                    }

                    return;
                case WorkflowDataKind.Binary:
                    ValidateBinary(value, path, errors);
                    return;
            }

            if (value is not JsonObject obj)
            {
                errors.Add($"{Label(path)} must be an object.");
                return;
            }

            foreach (var field in model.Fields)
            {
                var fieldPath = string.IsNullOrEmpty(path) ? field.Name : $"{path}.{field.Name}";
                if (!obj.TryGetPropertyValue(field.Name, out var fieldValue) || fieldValue is null)
                {
                    if (field.Required)
                    {
                        errors.Add($"{Label(fieldPath)} is required.");
                    }

                    continue;
                }

                ValidateField(field, fieldValue, modelsByPath, fieldPath, errors, visiting);
            }
        }
        finally
        {
            visiting.Remove(model.SourcePath);
        }
    }

    /// <summary>
    /// A binary value is an artifact reference, never bytes in a run record.
    /// The runtime writes the file and returns its identity and location.
    /// </summary>
    private static void ValidateBinary(JsonNode? value, string path, List<string> errors)
    {
        if (value is not JsonObject reference)
        {
            errors.Add($"{Label(path)} must be an artifact reference object.");
            return;
        }

        RequireString(reference, "artifactId", path, errors);
        RequireString(reference, "mediaType", path, errors);
        RequireString(reference, "path", path, errors);

        if (!reference.TryGetPropertyValue("sha256", out var hash)
            || hash is not JsonValue hashValue
            || !hashValue.TryGetValue<string>(out var sha256)
            || sha256.Length != 64
            || !sha256.All(character => char.IsAsciiHexDigitLower(character)))
        {
            errors.Add($"{Label(path)} 'sha256' must be 64 lowercase hex characters.");
        }

        if (!reference.TryGetPropertyValue("byteLength", out var length)
            || length is null
            || !TryGetInteger(length, out var bytes)
            || bytes <= 0)
        {
            errors.Add($"{Label(path)} 'byteLength' must be a positive integer.");
        }
    }

    private static void RequireString(
        JsonObject reference,
        string name,
        string path,
        List<string> errors)
    {
        if (!reference.TryGetPropertyValue(name, out var node)
            || node is not JsonValue value
            || !value.TryGetValue<string>(out var text)
            || string.IsNullOrWhiteSpace(text))
        {
            errors.Add($"{Label(path)} '{name}' must be a non-empty string.");
        }
    }

    private static void ValidateField(
        WorkflowModelField field,
        JsonNode value,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        string path,
        List<string> errors,
        HashSet<string> visiting)
    {
        switch (field.Type)
        {
            case WorkflowFieldType.String:
                ValidateString(field, value, path, errors);
                break;
            case WorkflowFieldType.Integer:
                if (!TryGetInteger(value, out _))
                {
                    errors.Add($"{Label(path)} must be an integer.");
                }
                else
                {
                    ValidateRange(field, value, path, errors, integer: true);
                }

                break;
            case WorkflowFieldType.Number:
                if (!TryGetNumber(value, out _))
                {
                    errors.Add($"{Label(path)} must be a number.");
                }
                else
                {
                    ValidateRange(field, value, path, errors, integer: false);
                }

                break;
            case WorkflowFieldType.Boolean:
                if (value is not JsonValue boolean || !boolean.TryGetValue<bool>(out _))
                {
                    errors.Add($"{Label(path)} must be a boolean.");
                }

                break;
            case WorkflowFieldType.Array:
                ValidateArray(field, value, modelsByPath, path, errors, visiting);
                break;
            case WorkflowFieldType.Reference:
                ValidateReference(field.Reference, value, modelsByPath, path, errors, visiting);
                break;
            case WorkflowFieldType.Object:
                if (value is not JsonObject)
                {
                    errors.Add($"{Label(path)} must be an object.");
                }

                break;
        }
    }

    private static void ValidateString(
        WorkflowModelField field,
        JsonNode value,
        string path,
        List<string> errors)
    {
        if (value is not JsonValue text || !text.TryGetValue<string>(out var content))
        {
            errors.Add($"{Label(path)} must be a string.");
            return;
        }

        if (field.Constraints.TryGetValue("min-length", out var min)
            && long.TryParse(min, out var minimum)
            && content.Length < minimum)
        {
            errors.Add($"{Label(path)} must be at least {minimum} characters.");
        }

        if (field.Constraints.TryGetValue("max-length", out var max)
            && long.TryParse(max, out var maximum)
            && content.Length > maximum)
        {
            errors.Add($"{Label(path)} must be at most {maximum} characters.");
        }

        if (field.Constraints.TryGetValue("pattern", out var pattern)
            && !Regex.IsMatch(content, pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
        {
            errors.Add($"{Label(path)} does not match pattern '{pattern}'.");
        }
    }

    private static void ValidateRange(
        WorkflowModelField field,
        JsonNode value,
        string path,
        List<string> errors,
        bool integer)
    {
        if (field.Constraints.TryGetValue("minimum", out var min)
            && double.TryParse(min, out var minimum)
            && GetNumber(value) < minimum)
        {
            errors.Add($"{Label(path)} must be at least {min}.");
        }

        if (field.Constraints.TryGetValue("maximum", out var max)
            && double.TryParse(max, out var maximum)
            && GetNumber(value) > maximum)
        {
            errors.Add($"{Label(path)} must be at most {max}.");
        }

        if (integer && !TryGetInteger(value, out _))
        {
            errors.Add($"{Label(path)} must be an integer.");
        }
    }

    private static void ValidateArray(
        WorkflowModelField field,
        JsonNode value,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        string path,
        List<string> errors,
        HashSet<string> visiting)
    {
        if (value is not JsonArray array)
        {
            errors.Add($"{Label(path)} must be an array.");
            return;
        }

        if (field.Constraints.TryGetValue("min-items", out var min)
            && long.TryParse(min, out var minimum)
            && array.Count < minimum)
        {
            errors.Add($"{Label(path)} must have at least {minimum} items.");
        }

        if (field.Constraints.TryGetValue("max-items", out var max)
            && long.TryParse(max, out var maximum)
            && array.Count > maximum)
        {
            errors.Add($"{Label(path)} must have at most {maximum} items.");
        }

        if (field.Items is null)
        {
            return;
        }

        for (var index = 0; index < array.Count; index++)
        {
            var itemPath = $"{path}[{index}]";
            var item = array[index];
            if (field.Items.Type == WorkflowFieldType.Reference)
            {
                ValidateReference(field.Items.Reference, item, modelsByPath, itemPath, errors, visiting);
                continue;
            }

            var scalar = new WorkflowModelField(
                "item",
                field.Items.Type,
                true,
                null,
                null,
                null,
                new Dictionary<string, string>());
            if (item is null)
            {
                errors.Add($"{Label(itemPath)} must not be null.");
                continue;
            }

            ValidateField(scalar, item, modelsByPath, itemPath, errors, visiting);
        }
    }

    private static void ValidateReference(
        string? reference,
        JsonNode? value,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        string path,
        List<string> errors,
        HashSet<string> visiting)
    {
        if (reference is null || !modelsByPath.TryGetValue(reference, out var model))
        {
            errors.Add($"{Label(path)} references a missing model.");
            return;
        }

        if (value is null)
        {
            errors.Add($"{Label(path)} must not be null.");
            return;
        }

        ValidateModel(model, value, modelsByPath, path, errors, visiting);
    }

    private static bool TryGetInteger(JsonNode value, out long result)
    {
        result = 0;
        if (value is not JsonValue json)
        {
            return false;
        }

        if (json.TryGetValue<long>(out result))
        {
            return true;
        }

        if (json.TryGetValue<int>(out var smaller))
        {
            result = smaller;
            return true;
        }

        return json.TryGetValue<JsonElement>(out var element)
            && element.ValueKind == JsonValueKind.Number
            && element.TryGetInt64(out result);
    }

    private static bool TryGetNumber(JsonNode value, out double result)
    {
        result = 0;
        if (value is not JsonValue json)
        {
            return false;
        }

        if (json.TryGetValue<double>(out result))
        {
            return true;
        }

        return json.TryGetValue<JsonElement>(out var element)
            && element.ValueKind == JsonValueKind.Number
            && element.TryGetDouble(out result);
    }

    private static double GetNumber(JsonNode value) =>
        TryGetNumber(value, out var result) ? result : double.NaN;

    private static string Label(string path) =>
        string.IsNullOrEmpty(path) ? "value" : $"'{path}'";
}
