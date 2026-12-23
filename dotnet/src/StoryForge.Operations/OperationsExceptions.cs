namespace StoryForge.Operations;

/// <summary>Base exception for operations domain failures with a stable code.</summary>
public class OperationsException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed class OperationsValidationException(
    string message,
    string code = "operations.validation-failed") : OperationsException(code, message);

public class OperationsConflictException(
    string message,
    string code = "operations.conflict") : OperationsException(code, message);

public sealed class OperationsReservationConflictException : OperationsConflictException
{
    public OperationsReservationConflictException(
        string failingResourceId,
        IReadOnlyList<string> competingReservationIds)
        : base(
            "The requested reservation conflicts with another reservation.",
            "operations.reservation-conflict")
    {
        FailingResourceId = failingResourceId;
        CompetingReservationIds = competingReservationIds;
    }

    public string FailingResourceId { get; }

    public IReadOnlyList<string> CompetingReservationIds { get; }
}

public sealed class OperationsNotFoundException(string resourceType, string resourceId)
    : OperationsException(
        "operations.not-found",
        $"{resourceType} '{resourceId}' was not found.")
{
    public string ResourceType { get; } = resourceType;

    public string ResourceId { get; } = resourceId;
}

public sealed class OperationsPreconditionFailedException(string message)
    : OperationsException("operations.precondition-failed", message);
