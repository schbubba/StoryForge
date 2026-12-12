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
