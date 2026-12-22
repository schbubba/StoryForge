namespace StoryForge.Operations;

/// <summary>Base exception for operations domain failures with a stable code.</summary>
public class OperationsException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed class OperationsValidationException(
    string message,
    string code = "operations.validation-failed") : OperationsException(code, message);

public sealed class OperationsConflictException(
    string message,
    string code = "operations.conflict") : OperationsException(code, message);

public sealed class OperationsPreconditionFailedException(string message)
    : OperationsException("operations.precondition-failed", message);
