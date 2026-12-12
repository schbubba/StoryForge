using StoryForge.Core.Workflows;

namespace StoryForge.Conductor.Workflows;

internal static class WorkflowValidatorSupport
{
    public static void Add(
        List<WorkflowDiagnostic> diagnostics,
        string code,
        string message,
        string file)
    {
        diagnostics.Add(new(code, message, file));
    }

    public static void ValidateMetadata(
        IReadOnlyDictionary<string, string> metadata,
        string owner,
        string file,
        List<WorkflowDiagnostic> diagnostics)
    {
        if (metadata.Count > WorkflowPackageConstants.MaxMetadataEntries)
        {
            Add(
                diagnostics,
                WorkflowDiagnosticCodes.MetadataInvalid,
                $"{owner} has {metadata.Count} metadata entries; at most "
                + $"{WorkflowPackageConstants.MaxMetadataEntries} are allowed.",
                file);
        }

        foreach (var pair in metadata)
        {
            if (!WorkflowContractRules.IsFieldName(pair.Key))
            {
                Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.MetadataInvalid,
                    $"{owner} metadata key '{pair.Key}' is not a valid field name.",
                    file);
                continue;
            }

            if (string.IsNullOrWhiteSpace(pair.Value))
            {
                Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.MetadataInvalid,
                    $"{owner} metadata '{pair.Key}' must not be empty.",
                    file);
            }
            else if (pair.Value.Length > WorkflowPackageConstants.MaxMetadataValueLength)
            {
                Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.MetadataInvalid,
                    $"{owner} metadata '{pair.Key}' must be at most "
                    + $"{WorkflowPackageConstants.MaxMetadataValueLength} characters.",
                    file);
            }
        }
    }

    public static void ValidateText(
        List<WorkflowDiagnostic> diagnostics,
        string code,
        string value,
        string name,
        int maximum,
        string file)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            Add(diagnostics, code, $"{name} is required.", file);
        }
        else if (value.Length > maximum)
        {
            Add(
                diagnostics,
                code,
                $"{name} must be at most {maximum} characters; it is {value.Length}.",
                file);
        }
    }
}
