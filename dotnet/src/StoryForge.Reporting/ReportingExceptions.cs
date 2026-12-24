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

/// <summary>Typed conflict for immutable versions, idempotency and job lease rules.</summary>
public sealed class ReportingConflictException(
    string message,
    string code = "report.conflict") : ReportingException(code, message);

/// <summary>Typed not-found failure that hides records outside the caller scope.</summary>
public sealed class ReportingNotFoundException(
    string message,
    string code = "report.not_found") : ReportingException(code, message);

/// <summary>Typed integrity failure for stored reporting data such as a tampered snapshot.</summary>
public sealed class ReportingCorruptionException(
    string message,
    string code = "report.snapshot.corrupt",
    Exception? inner = null) : ReportingException(code, message)
{
    public Exception? Inner { get; } = inner;
}
