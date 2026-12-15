namespace StoryForge.Core.Projects;

/// <summary>Result of a conditional project write.</summary>
public enum ProjectConditionalOutcome
{
    Success,
    NotFound,
    PreconditionFailed,
}

/// <summary>The written project on success, or null when the write was refused.</summary>
public sealed record ProjectConditionalResult(
    ProjectConditionalOutcome Outcome,
    ProjectRecord? Project);
