using System.Globalization;
using System.Text.Json.Nodes;
using StoryForge.Core.Workflows;

namespace StoryForge.Conductor.Workflows;

/// <summary>
/// Builds a provider-neutral JSON Schema from a package data model. The schema
/// describes the declared shape and constraints so a provider that supports
/// structured output can enforce them before the conductor validates the result.
/// </summary>
public static class WorkflowJsonSchemaBuilder
{
    public static JsonObject Build(
        WorkflowModelDefinition model,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(modelsByPath);
        return BuildModel(model, modelsByPath, new HashSet<string>(StringComparer.Ordinal));
    }

    private static JsonObject BuildModel(
        WorkflowModelDefinition model,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        HashSet<string> visiting)
    {
        if (!visiting.Add(model.SourcePath))
        {
            return new JsonObject { ["type"] = "object" };
        }

        try
        {
            switch (model.Kind)
            {
                case WorkflowDataKind.Text:
                    return new JsonObject { ["type"] = "string" };
                case WorkflowDataKind.Binary:
                    return new JsonObject { ["type"] = "object" };
            }

            var schema = new JsonObject { ["type"] = "object" };
            var properties = new JsonObject();
            var required = new JsonArray();
            foreach (var field in model.Fields)
            {
                properties[field.Name] = BuildField(field, modelsByPath, visiting);
                if (field.Required)
                {
                    required.Add(field.Name);
                }
            }

            schema["properties"] = properties;
            if (required.Count > 0)
            {
                schema["required"] = required;
            }

            schema["additionalProperties"] = false;
            return schema;
        }
        finally
        {
            visiting.Remove(model.SourcePath);
        }
    }

    private static JsonObject BuildField(
        WorkflowModelField field,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        HashSet<string> visiting)
    {
        var schema = field.Type switch
        {
            WorkflowFieldType.String => new JsonObject { ["type"] = "string" },
            WorkflowFieldType.Integer => new JsonObject { ["type"] = "integer" },
            WorkflowFieldType.Number => new JsonObject { ["type"] = "number" },
            WorkflowFieldType.Boolean => new JsonObject { ["type"] = "boolean" },
            WorkflowFieldType.Object => new JsonObject { ["type"] = "object" },
            WorkflowFieldType.Reference => BuildReference(field.Reference, modelsByPath, visiting),
            WorkflowFieldType.Array => BuildArray(field, modelsByPath, visiting),
            _ => new JsonObject(),
        };

        AddNumericConstraint(field.Constraints, "min-length", schema, "minLength");
        AddNumericConstraint(field.Constraints, "max-length", schema, "maxLength");
        AddNumericConstraint(field.Constraints, "minimum", schema, "minimum");
        AddNumericConstraint(field.Constraints, "maximum", schema, "maximum");
        AddNumericConstraint(field.Constraints, "min-items", schema, "minItems");
        AddNumericConstraint(field.Constraints, "max-items", schema, "maxItems");
        if (field.Constraints.TryGetValue("pattern", out var pattern)
            && !string.IsNullOrWhiteSpace(pattern))
        {
            schema["pattern"] = pattern;
        }

        return schema;
    }

    private static JsonObject BuildArray(
        WorkflowModelField field,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        HashSet<string> visiting)
    {
        var schema = new JsonObject { ["type"] = "array" };
        if (field.Items is null)
        {
            return schema;
        }

        schema["items"] = field.Items.Type switch
        {
            WorkflowFieldType.Reference => BuildReference(
                field.Items.Reference,
                modelsByPath,
                visiting),
            WorkflowFieldType.String => new JsonObject { ["type"] = "string" },
            WorkflowFieldType.Integer => new JsonObject { ["type"] = "integer" },
            WorkflowFieldType.Number => new JsonObject { ["type"] = "number" },
            WorkflowFieldType.Boolean => new JsonObject { ["type"] = "boolean" },
            WorkflowFieldType.Object => new JsonObject { ["type"] = "object" },
            _ => new JsonObject(),
        };
        return schema;
    }

    private static JsonObject BuildReference(
        string? reference,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        HashSet<string> visiting)
    {
        if (reference is not null && modelsByPath.TryGetValue(reference, out var model))
        {
            return BuildModel(model, modelsByPath, visiting);
        }

        return new JsonObject { ["type"] = "object" };
    }

    private static void AddNumericConstraint(
        IReadOnlyDictionary<string, string> constraints,
        string name,
        JsonObject schema,
        string keyword)
    {
        if (!constraints.TryGetValue(name, out var raw)
            || string.IsNullOrWhiteSpace(raw))
        {
            return;
        }

        if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole))
        {
            schema[keyword] = whole;
        }
        else if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var real))
        {
            schema[keyword] = real;
        }
    }
}
