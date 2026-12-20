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

    /// <summary>Builds the schema for the run-start inputs object keyed by input name.</summary>
    public static JsonObject BuildInputs(WorkflowPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        var modelsByPath = ModelsByPath(package);
        var schema = new JsonObject { ["type"] = "object" };
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var input in package.Inputs)
        {
            var property = BuildNamedModel(input.ModelPath, input.Description, modelsByPath);
            properties[input.Name] = property;
            if (input.Required)
            {
                required.Add(input.Name);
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

    /// <summary>Builds the schema for declared workflow outputs keyed by output name.</summary>
    public static JsonObject BuildOutputs(WorkflowPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        if (package.Outputs.Count == 0)
        {
            return new JsonObject();
        }

        var modelsByPath = ModelsByPath(package);
        var schema = new JsonObject { ["type"] = "object" };
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var output in package.Outputs)
        {
            properties[output.Name] = BuildNamedModel(output.ModelPath, null, modelsByPath);
            required.Add(output.Name);
        }

        schema["properties"] = properties;
        schema["required"] = required;
        schema["additionalProperties"] = false;
        return schema;
    }

    private static Dictionary<string, WorkflowModelDefinition> ModelsByPath(WorkflowPackage package) =>
        package.Models.ToDictionary(model => model.SourcePath, StringComparer.Ordinal);

    private static JsonObject BuildNamedModel(
        string modelPath,
        string? description,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath)
    {
        var schema = modelsByPath.TryGetValue(modelPath, out var model)
            ? BuildModel(model, modelsByPath, new HashSet<string>(StringComparer.Ordinal))
            : new JsonObject { ["type"] = "object" };
        if (!string.IsNullOrWhiteSpace(description))
        {
            schema["description"] = description;
        }

        return schema;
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
            JsonObject schema;
            switch (model.Kind)
            {
                case WorkflowDataKind.Text:
                    schema = new JsonObject { ["type"] = "string" };
                    break;
                case WorkflowDataKind.Binary:
                    schema = BuildBinary();
                    break;
                default:
                    schema = new JsonObject { ["type"] = "object" };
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
                    break;
            }

            if (!string.IsNullOrWhiteSpace(model.Description))
            {
                schema["description"] = model.Description;
            }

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

        if (!string.IsNullOrWhiteSpace(field.Description))
        {
            schema["description"] = field.Description;
        }

        return schema;
    }

    private static JsonObject BuildBinary() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["artifactId"] = new JsonObject
            {
                ["type"] = "string",
                ["description"] = "Stored artifact id.",
            },
            ["mediaType"] = new JsonObject
            {
                ["type"] = "string",
                ["description"] = "Media type of the stored bytes.",
            },
            ["path"] = new JsonObject
            {
                ["type"] = "string",
                ["description"] = "Artifact location relative to the artifact store.",
            },
            ["sha256"] = new JsonObject
            {
                ["type"] = "string",
                ["pattern"] = "^[0-9a-f]{64}$",
                ["description"] = "Lowercase hex SHA-256 of the stored bytes.",
            },
            ["byteLength"] = new JsonObject
            {
                ["type"] = "integer",
                ["minimum"] = 1,
                ["description"] = "Size of the stored bytes.",
            },
        },
        ["required"] = new JsonArray(
            "artifactId",
            "mediaType",
            "path",
            "sha256",
            "byteLength"),
        ["additionalProperties"] = false,
    };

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
