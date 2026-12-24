namespace StoryForge.Conductor.Projects;

/// <summary>
/// The on-disk layout of organization-owned documents. Document bytes live
/// below <c>&lt;data&gt;/organizations/&lt;organizationId&gt;/documents/</c>,
/// separate from project artifact directories.
/// </summary>
public static class OrganizationStorage
{
    /// <summary>True when an id can be one directory name below <c>organizations/</c>.</summary>
    public static bool IsSafeOrganizationId(string organizationId)
    {
        if (string.IsNullOrWhiteSpace(organizationId) || organizationId.Length > 128)
        {
            return false;
        }

        if (!char.IsAsciiLetterOrDigit(organizationId[0]))
        {
            return false;
        }

        return organizationId.All(character =>
            char.IsAsciiLetterOrDigit(character) || character is '_' or '-');
    }

    /// <summary>Validates an organization id for the document storage boundary.</summary>
    public static string ValidateOrganizationId(string organizationId, string parameter = "organizationId")
    {
        if (!IsSafeOrganizationId(organizationId))
        {
            throw new ArgumentException(
                "Organization id must start with a letter or digit and contain only "
                + "letters, digits, underscores or hyphens.",
                parameter);
        }

        return organizationId;
    }

    /// <summary>The directory that holds one organization's files.</summary>
    public static string OrganizationDirectory(string databasePath, string organizationId) =>
        Path.Combine(
            ProjectStorage.DataDirectory(databasePath),
            "organizations",
            ValidateOrganizationId(organizationId));

    /// <summary>The document files of one organization.</summary>
    public static string DocumentsDirectory(string databasePath, string organizationId) =>
        Path.Combine(OrganizationDirectory(databasePath, organizationId), "documents");

    /// <summary>The database-relative path of one new organization document file.</summary>
    public static string DocumentRelativePath(string organizationId, string fileName)
    {
        ValidateOrganizationId(organizationId);
        if (string.IsNullOrWhiteSpace(fileName)
            || fileName != Path.GetFileName(fileName)
            || fileName is "." or ".."
            || fileName.Any(character =>
                char.IsControl(character) || character is '/' or '\\'))
        {
            throw new ArgumentException("Document file name is not safe.", nameof(fileName));
        }

        return Path.Combine("organizations", organizationId, "documents", fileName)
            .Replace('\\', '/');
    }
}
