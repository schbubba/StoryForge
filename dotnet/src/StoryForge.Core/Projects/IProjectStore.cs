namespace StoryForge.Core.Projects;

/// <summary>
/// Stores projects and their run counts. The SQLite implementation lives in the
/// conductor; Core holds the contract.
/// </summary>
public interface IProjectStore
{
    /// <summary>Creates an active project with optional safe settings JSON.</summary>
    ProjectRecord Create(
        string name,
        string? description,
        string? settingsJson = null,
        string? ownerUserId = null);

    /// <summary>Creates an active project in one organization.</summary>
    ProjectRecord CreateInOrganization(
        string name,
        string? description,
        string? settingsJson,
        string? ownerUserId,
        string organizationId) => Create(name, description, settingsJson, ownerUserId);

    /// <summary>Changes the project owner while keeping the project in its organization.</summary>
    ProjectRecord? TransferOwner(string projectId, string ownerUserId) =>
        throw new NotSupportedException();

    /// <summary>Reads one project, or null.</summary>
    ProjectRecord? Get(string projectId);

    /// <summary>Projects by most recent change, with run counts.</summary>
    IReadOnlyList<ProjectSummaryRecord> List(
        bool includeArchived,
        int limit = 50,
        int offset = 0);

    /// <summary>Updates the name and description. Null leaves a field unchanged.</summary>
    ProjectRecord? Update(string projectId, string? name, string? description);

    /// <summary>Moves a project to a new status, or returns null when it is absent.</summary>
    ProjectRecord? SetStatus(string projectId, string status);

    /// <summary>
    /// Updates the name, description or settings when the If-Match precondition
    /// names the current project. The check and write share one transaction.
    /// </summary>
    ProjectConditionalResult UpdateIfMatch(
        string projectId,
        string? name,
        string? description,
        string? settingsJson,
        string? ifMatchHeader);

    /// <summary>
    /// Changes status when the If-Match precondition names the current project.
    /// The check, active-run guard and write share one transaction.
    /// </summary>
    void DeleteForAuditRollback(string projectId) =>
        throw new NotSupportedException();

    void RestoreForAuditRollback(ProjectRecord project) =>
        throw new NotSupportedException();

    ProjectConditionalResult SetStatusIfMatch(
        string projectId,
        string status,
        string? ifMatchHeader);

    /// <summary>Replaces the safe settings JSON, or returns null when absent.</summary>
    ProjectRecord? UpdateSettings(string projectId, string settingsJson);

}
