using StoryForge.Conductor.Workflows;
using StoryForge.Core.Workflows;

namespace StoryForge.App.Web.Workflows;

/// <summary>The workflow package ownership scopes reported by the API.</summary>
internal static class WorkflowScopes
{
    public const string Installation = "installation";
    public const string Organization = "organization";

    public static string Normalize(string? scope)
    {
        if (string.IsNullOrWhiteSpace(scope))
        {
            return Installation;
        }

        var normalized = scope.Trim().ToLowerInvariant();
        if (normalized is Installation or Organization)
        {
            return normalized;
        }

        throw new ArgumentException(
            "The workflow scope must be 'installation' or 'organization'.",
            nameof(scope));
    }
}

/// <summary>Paths and validation for organization-scoped workflow storage.</summary>
internal static class WorkflowStorageLayout
{
    public const string TemporaryDirectoryName = "tmp";

    public static bool IsValidDraftId(string? draftId) =>
        !string.IsNullOrWhiteSpace(draftId)
        && draftId.Length <= 64
        && draftId[0] != '-'
        && draftId.All(character =>
            char.IsAsciiLetterLower(character)
            || char.IsAsciiDigit(character)
            || character == '-');

    public static bool IsValidOrganizationId(string? organizationId) =>
        !string.IsNullOrWhiteSpace(organizationId)
        && organizationId.Length <= 128
        && organizationId[0] != '-'
        && organizationId.All(character =>
            char.IsAsciiLetterOrDigit(character)
            || character is '_' or '-');

    public static string ValidateOrganizationId(string? organizationId)
    {
        if (!IsValidOrganizationId(organizationId))
        {
            throw new ArgumentException(
                "The active organization id cannot be used as a workflow storage directory.",
                nameof(organizationId));
        }

        return organizationId!;
    }

    public static string DataWorkflowsDirectory(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        return Path.Combine(Path.GetFullPath(dataDirectory), "workflows");
    }

    public static string WorkflowBuilderDirectory(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        return Path.Combine(Path.GetFullPath(dataDirectory), "workflow-builder");
    }

    public static string LegacyDraftsDirectory(string dataDirectory) =>
        Path.Combine(WorkflowBuilderDirectory(dataDirectory), "drafts");

    public static string OrganizationWorkflowsRoot(string dataDirectory, string organizationId)
    {
        var organization = ValidateOrganizationId(organizationId);
        return Path.Combine(DataWorkflowsDirectory(dataDirectory), organization);
    }

    public static string OrganizationBuilderRoot(string dataDirectory, string organizationId)
    {
        var organization = ValidateOrganizationId(organizationId);
        return Path.Combine(
            WorkflowBuilderDirectory(dataDirectory),
            "organizations",
            organization);
    }

    public static string OrganizationDraftsDirectory(string dataDirectory, string organizationId) =>
        Path.Combine(OrganizationBuilderRoot(dataDirectory, organizationId), "drafts");

    public static string OrganizationTemporaryDirectory(string dataDirectory, string organizationId) =>
        Path.Combine(
            OrganizationBuilderRoot(dataDirectory, organizationId),
            TemporaryDirectoryName);

    public static bool IsInside(string root, string target)
    {
        var relative = Path.GetRelativePath(root, target);
        return relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && !Path.IsPathRooted(relative);
    }
}

/// <summary>One visible workflow package with its owning root scope and relative path.</summary>
internal sealed record WorkflowCatalogPackage(
    WorkflowPackage Package,
    string Scope,
    string Path)
{
    public WorkflowPackageSummaryDto ToSummary() => new(
        Package.Id,
        Package.Name,
        Package.Version,
        Package.Description,
        string.IsNullOrWhiteSpace(Package.Category) ? null : Package.Category.Trim(),
        string.IsNullOrWhiteSpace(Package.Subcategory) ? null : Package.Subcategory.Trim(),
        Path,
        Package.Metadata,
        Scope);
}

/// <summary>The merged visible catalog for one active organization.</summary>
internal sealed record WorkflowCatalogDiscovery(
    IReadOnlyList<WorkflowCatalogPackage> Packages,
    IReadOnlyList<WorkflowDiagnostic> Diagnostics,
    IReadOnlySet<string> CollidingIds);

/// <summary>
/// Discovers the shared installation catalog and one organization's published
/// catalog. The conductor loader stays per-directory; this layer owns scope,
/// collision handling and visible diagnostics.
/// </summary>
internal sealed class WorkflowCatalog
{
    private readonly string _installationRoot;
    private readonly string? _dataDirectory;
    private readonly WorkflowPackageLoader _loader;

    public WorkflowCatalog(
        string workflowsDirectory,
        string? dataDirectory = null,
        WorkflowPackageLoader? loader = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowsDirectory);
        _installationRoot = Path.GetFullPath(workflowsDirectory);
        _dataDirectory = string.IsNullOrWhiteSpace(dataDirectory)
            ? null
            : Path.GetFullPath(dataDirectory);
        _loader = loader ?? new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
    }

    public string OrganizationRoot(string organizationId)
    {
        if (_dataDirectory is null)
        {
            throw new ArgumentException(
                "The organization workflow root is not available.",
                nameof(organizationId));
        }

        return WorkflowStorageLayout.OrganizationWorkflowsRoot(_dataDirectory, organizationId);
    }

    public WorkflowPackage? FindPackage(
        string organizationId,
        string? id,
        string? version)
    {
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(version))
        {
            return null;
        }

        return Discover(organizationId).Packages.FirstOrDefault(candidate =>
            string.Equals(candidate.Package.Id, id.Trim(), StringComparison.Ordinal)
            && string.Equals(candidate.Package.Version, version.Trim(), StringComparison.Ordinal))
            ?.Package;
    }

    public WorkflowCatalogDiscovery Discover(string organizationId)
    {
        WorkflowStorageLayout.ValidateOrganizationId(organizationId);

        var installation = _loader.Discover(_installationRoot);
        var organizationRoot = OrganizationRootIfConfigured(organizationId);
        WorkflowPackageDiscoveryResult? organization = null;
        if (organizationRoot is not null && Directory.Exists(organizationRoot))
        {
            organization = _loader.Discover(organizationRoot);
        }

        var installationPackages = installation.Packages
            .Select(package => new WorkflowCatalogPackage(
                package,
                WorkflowScopes.Installation,
                Relative(_installationRoot, package.RootDirectory)))
            .ToList();
        var organizationPackages = organization?.Packages
            .Select(package => new WorkflowCatalogPackage(
                package,
                WorkflowScopes.Organization,
                Relative(organizationRoot!, package.RootDirectory)))
            .ToList()
            ?? [];

        var installationIds = installation.Packages
            .Select(package => package.Id)
            .ToHashSet(StringComparer.Ordinal);
        var organizationIds = organization?.Packages
            .Select(package => package.Id)
            .ToHashSet(StringComparer.Ordinal)
            ?? new HashSet<string>(StringComparer.Ordinal);
        var collisions = installationIds
            .Where(organizationIds.Contains)
            .ToHashSet(StringComparer.Ordinal);

        var packages = installationPackages
            .Concat(organizationPackages)
            .Where(item => !collisions.Contains(item.Package.Id))
            .ToArray();

        var roots = new List<string> { _installationRoot };
        if (organizationRoot is not null)
        {
            roots.Add(organizationRoot);
        }

        var diagnostics = new List<WorkflowDiagnostic>();
        diagnostics.AddRange(Sanitize(installation.Diagnostics, roots));
        if (organization is not null)
        {
            diagnostics.AddRange(Sanitize(organization.Diagnostics, roots));
        }

        foreach (var id in collisions.OrderBy(value => value, StringComparer.Ordinal))
        {
            diagnostics.Add(new WorkflowDiagnostic(
                WorkflowDiagnosticCodes.ScopeCollision,
                $"Workflow id '{id}' exists in both the installation and organization catalogs and is hidden. Rename one workflow id."));
        }

        return new(packages, diagnostics, collisions);
    }

    /// <summary>
    /// Resolves a validation path below the selected visible root of the active
    /// organization. Unknown scopes, unavailable roots and escaping paths are
    /// rejected with an argument error.
    /// </summary>
    public (string Relative, string Absolute, string Root) ResolveValidationTarget(
        string organizationId,
        string path,
        string? scope)
    {
        var selectedScope = WorkflowScopes.Normalize(scope);
        var root = selectedScope == WorkflowScopes.Installation
            ? _installationRoot
            : _dataDirectory is null
                ? throw new ArgumentException(
                    "The organization workflow root is not available.",
                    nameof(scope))
                : WorkflowStorageLayout.OrganizationWorkflowsRoot(_dataDirectory, organizationId);

        if (!Directory.Exists(root))
        {
            throw new ArgumentException(
                $"The {selectedScope} workflow root is not available.",
                nameof(scope));
        }

        var resolved = ResolveUnderRoot(root, path);
        return (resolved.Relative, resolved.Absolute, root);
    }

    /// <summary>Replaces absolute root paths in loader diagnostics.</summary>
    public static IReadOnlyList<WorkflowDiagnostic> SanitizeDiagnostics(
        IReadOnlyList<WorkflowDiagnostic> diagnostics,
        params string[] roots) =>
        Sanitize(diagnostics, roots);

    private string? OrganizationRootIfConfigured(string organizationId) =>
        _dataDirectory is null
            ? null
            : WorkflowStorageLayout.OrganizationWorkflowsRoot(_dataDirectory, organizationId);

    private static (string Relative, string Absolute) ResolveUnderRoot(string root, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("A package-relative path is required.", nameof(path));
        }

        var raw = path.Trim().Replace('\\', '/');
        if (raw == ".")
        {
            return (".", root);
        }

        if (raw.StartsWith('/') || Path.IsPathRooted(path))
        {
            throw new ArgumentException(
                "The path must be a package directory below the workflow root.",
                nameof(path));
        }

        var segments = raw.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0
            || segments.Any(segment =>
                segment is "." or ".." || segment.Contains(':') || string.IsNullOrWhiteSpace(segment)))
        {
            throw new ArgumentException(
                "The path must not contain '.' or '..' segments.",
                nameof(path));
        }

        var normalized = string.Join('/', segments);
        string target;
        try
        {
            target = Path.GetFullPath(Path.Combine(
                root,
                normalized.Replace('/', Path.DirectorySeparatorChar)));
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ArgumentException(
                "The path must stay inside the workflow root.",
                nameof(path),
                exception);
        }

        if (!WorkflowStorageLayout.IsInside(root, target))
        {
            throw new ArgumentException(
                "The path must stay inside the workflow root.",
                nameof(path));
        }

        return (normalized, target);
    }

    private static string Relative(string root, string directory)
    {
        var relative = Path.GetRelativePath(root, directory);
        return string.IsNullOrEmpty(relative) ? "." : relative.Replace('\\', '/');
    }

    private static IReadOnlyList<WorkflowDiagnostic> Sanitize(
        IReadOnlyList<WorkflowDiagnostic> diagnostics,
        IReadOnlyList<string> roots)
    {
        if (diagnostics.Count == 0)
        {
            return [];
        }

        var replacements = roots
            .SelectMany(root => new[] { root, root.Replace('\\', '/') })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(root => root.Length)
            .ToArray();
        return diagnostics
            .Select(diagnostic => diagnostic with
            {
                Message = SanitizeText(diagnostic.Message, replacements),
                File = SanitizeOptionalText(diagnostic.File, replacements),
                Package = SanitizeOptionalText(diagnostic.Package, replacements),
            })
            .ToArray();
    }

    private static string SanitizeText(string value, string[] replacements)
    {
        foreach (var root in replacements)
        {
            value = value.Replace(root, ".", StringComparison.OrdinalIgnoreCase);
        }

        return value;
    }

    private static string? SanitizeOptionalText(string? value, string[] replacements) =>
        value is null ? null : SanitizeText(value, replacements);
}
