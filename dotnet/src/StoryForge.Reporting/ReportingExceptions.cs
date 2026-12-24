namespace StoryForge.Reporting;

/// <summary>Base exception for reporting domain failures with a stable code.</summary>
public class ReportingException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>Typed validation failure for definitions, templates, datasets, models and renderer contracts.</summary>
public sealed class ReportingValidationException(
    string message,
    string code = "reporting.validation-failed") : ReportingException(code, message);
