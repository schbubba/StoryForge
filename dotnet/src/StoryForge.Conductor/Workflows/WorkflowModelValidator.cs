using System.Text.RegularExpressions;
using StoryForge.Core.Workflows;

namespace StoryForge.Conductor.Workflows;

internal static class WorkflowModelValidator
{
    public static void Validate(
        WorkflowModelDefinition model,
        List<WorkflowDiagnostic> diagnostics)
    {
        if (!WorkflowContractRules.IsSlug(model.Id))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.ModelInvalid,
                $"Model id '{model.Id}' must be a lowercase slug.",
                model.SourcePath);
        }

        WorkflowValidatorSupport.ValidateText(
            diagnostics,
            WorkflowDiagnosticCodes.ModelInvalid,
            model.Name,
            "model name",
            WorkflowPackageConstants.MaxNameLength,
            model.SourcePath);
        WorkflowValidatorSupport.ValidateText(
            diagnostics,
            WorkflowDiagnosticCodes.ModelInvalid,
            model.Description,
            "model description",
            WorkflowPackageConstants.MaxDescriptionLength,
            model.SourcePath);

        if (!WorkflowContractRules.IsVersion(model.Version))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.ModelInvalid,
                $"Model '{model.Id}' version '{model.Version}' must use major.minor.patch.",
                model.SourcePath);
        }

        if (model.Kind == WorkflowDataKind.Object && model.Fields.Count == 0)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.ModelInvalid,
                $"Object model '{model.Id}' must declare at least one field.",
                model.SourcePath);
        }

        if (model.Kind != WorkflowDataKind.Object && model.Fields.Count > 0)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.ModelInvalid,
                $"Model '{model.Id}' has fields, so its kind must be object.",
                model.SourcePath);
        }

        var fields = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in model.Fields)
        {
            if (!WorkflowContractRules.IsFieldName(field.Name))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.FieldInvalid,
                    $"Model '{model.Id}' field '{field.Name}' is not a valid field name.",
                    model.SourcePath);
            }

            if (!fields.Add(field.Name))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.FieldInvalid,
                    $"Model '{model.Id}' declares field '{field.Name}' more than once.",
                    model.SourcePath);
            }

            if (field.Type == WorkflowFieldType.Reference && field.Reference is null)
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.FieldReference,
                    $"Field '{field.Name}' has type reference but no model path.",
                    model.SourcePath);
            }

            if (field.Type != WorkflowFieldType.Reference && field.Reference is not null)
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.FieldReference,
                    $"Field '{field.Name}' has a model path, so its type must be reference.",
                    model.SourcePath);
            }

            ValidateArrayItems(model, field, diagnostics);
            ValidateConstraints(model, field, diagnostics);
        }
    }

    public static void ValidateReferences(
        WorkflowModelDefinition model,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        List<WorkflowDiagnostic> diagnostics)
    {
        foreach (var field in model.Fields)
        {
            ValidateReference(model, field.Name, "Field", field.Reference, modelsByPath, diagnostics);
            ValidateReference(
                model,
                field.Name,
                "Field items",
                field.Items?.Reference,
                modelsByPath,
                diagnostics);

            if (field.Items?.Reference is { } itemReference
                && modelsByPath.TryGetValue(itemReference, out var itemModel)
                && itemModel.Kind != WorkflowDataKind.Object)
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.FieldInvalid,
                    $"Field '{field.Name}' items model '{itemReference}' must be an object model.",
                    model.SourcePath);
            }
        }
    }

    private static void ValidateReference(
        WorkflowModelDefinition model,
        string fieldName,
        string label,
        string? reference,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        List<WorkflowDiagnostic> diagnostics)
    {
        if (reference is null)
        {
            return;
        }

        if (reference == model.SourcePath)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.FieldReference,
                $"{label} '{fieldName}' must not reference its own model.",
                model.SourcePath);
        }
        else if (!modelsByPath.ContainsKey(reference))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.FieldReference,
                $"{label} '{fieldName}' references missing model '{reference}'.",
                model.SourcePath);
        }
    }

    private static void ValidateArrayItems(
        WorkflowModelDefinition model,
        WorkflowModelField field,
        List<WorkflowDiagnostic> diagnostics)
    {
        if (field.Items is null)
        {
            return;
        }

        if (field.Type != WorkflowFieldType.Array)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.FieldInvalid,
                $"Field '{field.Name}' has items, so its type must be array.",
                model.SourcePath);
        }

        if (field.Items.Type == WorkflowFieldType.Reference && field.Items.Reference is null)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.FieldReference,
                $"Field '{field.Name}' items has type reference but no model path.",
                model.SourcePath);
        }

        if (field.Items.Type != WorkflowFieldType.Reference && field.Items.Reference is not null)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.FieldReference,
                $"Field '{field.Name}' items has a model path, so its type must be reference.",
                model.SourcePath);
        }

        if (field.Items.Type is WorkflowFieldType.Object or WorkflowFieldType.Array)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.FieldInvalid,
                $"Field '{field.Name}' items type '{field.Items.Type}' is not supported.",
                model.SourcePath);
        }
    }

    private static void ValidateConstraints(
        WorkflowModelDefinition model,
        WorkflowModelField field,
        List<WorkflowDiagnostic> diagnostics)
    {
        var allowed = field.Type switch
        {
            WorkflowFieldType.String => new[] { "min-length", "max-length", "pattern" },
            WorkflowFieldType.Integer or WorkflowFieldType.Number =>
                new[] { "minimum", "maximum" },
            WorkflowFieldType.Array => new[] { "min-items", "max-items" },
            _ => Array.Empty<string>()
        };

        foreach (var constraint in field.Constraints)
        {
            if (!allowed.Contains(constraint.Key, StringComparer.Ordinal))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.ConstraintInvalid,
                    $"Field '{field.Name}' does not support constraint '{constraint.Key}'.",
                    model.SourcePath);
                continue;
            }

            var valid = constraint.Key switch
            {
                "min-length" or "max-length" => WorkflowPackageRules.TryParseInteger(
                    constraint.Value,
                    out var length) && length >= 0,
                "min-items" or "max-items" => WorkflowPackageRules.TryParseInteger(
                    constraint.Value,
                    out var count) && count >= 0,
                "minimum" or "maximum" => field.Type == WorkflowFieldType.Integer
                    ? WorkflowPackageRules.TryParseInteger(constraint.Value, out _)
                    : WorkflowPackageRules.TryParseNumber(constraint.Value, out _),
                "pattern" => IsPattern(constraint.Value),
                _ => false
            };

            if (!valid)
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.ConstraintInvalid,
                    $"Field '{field.Name}' constraint '{constraint.Key}' has invalid value "
                    + $"'{constraint.Value}'.",
                    model.SourcePath);
            }
        }

        ValidateRange(field, "min-length", "max-length", false, model.SourcePath, diagnostics);
        ValidateRange(
            field,
            "minimum",
            "maximum",
            field.Type == WorkflowFieldType.Number,
            model.SourcePath,
            diagnostics);
        ValidateRange(field, "min-items", "max-items", false, model.SourcePath, diagnostics);
    }

    private static void ValidateRange(
        WorkflowModelField field,
        string minimumKey,
        string maximumKey,
        bool decimalRange,
        string file,
        List<WorkflowDiagnostic> diagnostics)
    {
        if (!field.Constraints.TryGetValue(minimumKey, out var minimum)
            || !field.Constraints.TryGetValue(maximumKey, out var maximum))
        {
            return;
        }

        if (decimalRange)
        {
            if (WorkflowPackageRules.TryParseNumber(minimum, out var low)
                && WorkflowPackageRules.TryParseNumber(maximum, out var high)
                && low > high)
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.ConstraintInvalid,
                    $"Field '{field.Name}' {minimumKey} must not be greater than {maximumKey}.",
                    file);
            }

            return;
        }

        if (WorkflowPackageRules.TryParseInteger(minimum, out var minimumValue)
            && WorkflowPackageRules.TryParseInteger(maximum, out var maximumValue)
            && minimumValue > maximumValue)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.ConstraintInvalid,
                $"Field '{field.Name}' {minimumKey} must not be greater than {maximumKey}.",
                file);
        }
    }

    private static bool IsPattern(string value)
    {
        try
        {
            _ = new Regex(value, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
