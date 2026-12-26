namespace StoryForge.App.Security;

/// <summary>
/// The stable permission identifiers used by the RBAC policy. Endpoints and
/// services ask for a permission, never for a role name.
/// </summary>
public static class RbacPermissions
{
    public const string OrganizationCreate = "organization.create";
    public const string OrganizationRead = "organization.read";
    public const string OrganizationUpdate = "organization.update";
    public const string OrganizationMembersRead = "organization.members.read";
    public const string OrganizationMembersManage = "organization.members.manage";
    public const string OrganizationOwnershipTransfer = "organization.ownership.transfer";
    public const string OrganizationRemove = "organization.remove";
    public const string OrganizationServiceIdentitiesRead = "organization.service_identities.read";
    public const string OrganizationServiceIdentitiesManage = "organization.service_identities.manage";
    public const string OrganizationAgentsRead = "organization.agents.read";
    public const string OrganizationAgentsManage = "organization.agents.manage";

    public const string ProjectCreate = "project.create";
    public const string ProjectRead = "project.read";
    public const string ProjectUpdate = "project.update";
    public const string ProjectArchive = "project.archive";
    public const string ProjectRestore = "project.restore";
    public const string ProjectMembersRead = "project.members.read";
    public const string ProjectMembersManage = "project.members.manage";
    public const string ProjectOwnershipTransfer = "project.ownership.transfer";
    public const string ProjectExport = "project.export";
    public const string ProjectConnectionsRead = "project.connections.read";
    public const string ProjectConnectionsManage = "project.connections.manage";

    public const string WorkflowRead = "workflow.read";
    public const string WorkflowWrite = "workflow.write";
    public const string WorkflowExecute = "workflow.execute";
    public const string ArtifactRead = "artifact.read";
    public const string ArtifactWrite = "artifact.write";
    public const string ApprovalReview = "approval.review";

    public const string ReportingRead = "reporting.read";
    public const string ReportingManage = "reporting.manage";
    public const string ReportingGenerate = "reporting.generate";

    public const string CalendarRead = "calendar.read";
    public const string CalendarWrite = "calendar.write";
    public const string CalendarManage = "calendar.manage";
    public const string CalendarConnectionsManage = "calendar.connections.manage";

    public const string OperationsRead = "operations.read";
    public const string OperationsWrite = "operations.write";
    public const string OperationsWorkWrite = "operations.work.write";
    public const string OperationsWorkAssign = "operations.work.assign";
    public const string OperationsDecisionReview = "operations.decision.review";
    public const string OperationsDefinitionsRead = "operations.definitions.read";
    public const string OperationsDefinitionsManage = "operations.definitions.manage";
    public const string OperationsRulesRead = "operations.rules.read";
    public const string OperationsRulesManage = "operations.rules.manage";
    public const string OperationsResourcesManage = "operations.resources.manage";
    public const string OperationsReservationsWrite = "operations.reservations.write";
    public const string OperationsIntegrationsManage = "operations.integrations.manage";

    public const string InstallationRead = "installation.read";
    public const string InstallationManage = "installation.manage";
    public const string AuthManage = "auth.manage";
    public const string ConnectionRead = "connection.read";
    public const string ConnectionManage = "connection.manage";

    public const string AuditRead = "audit.read";
    public const string AuditExport = "audit.export";
    public const string AuditManage = "audit.manage";

    public static readonly IReadOnlyList<string> All =
    [
        OrganizationCreate,
        OrganizationRead,
        OrganizationUpdate,
        OrganizationMembersRead,
        OrganizationMembersManage,
        OrganizationOwnershipTransfer,
        OrganizationRemove,
        OrganizationServiceIdentitiesRead,
        OrganizationServiceIdentitiesManage,
        OrganizationAgentsRead,
        OrganizationAgentsManage,
        ProjectCreate,
        ProjectRead,
        ProjectUpdate,
        ProjectArchive,
        ProjectRestore,
        ProjectMembersRead,
        ProjectMembersManage,
        ProjectOwnershipTransfer,
        ProjectExport,
        ProjectConnectionsRead,
        ProjectConnectionsManage,
        WorkflowRead,
        WorkflowWrite,
        WorkflowExecute,
        ArtifactRead,
        ArtifactWrite,
        ApprovalReview,
        ReportingRead,
        ReportingManage,
        ReportingGenerate,
        CalendarRead,
        CalendarWrite,
        CalendarManage,
        CalendarConnectionsManage,
        OperationsRead,
        OperationsWrite,
        OperationsWorkWrite,
        OperationsWorkAssign,
        OperationsDecisionReview,
        OperationsDefinitionsRead,
        OperationsDefinitionsManage,
        OperationsRulesRead,
        OperationsRulesManage,
        OperationsResourcesManage,
        OperationsReservationsWrite,
        OperationsIntegrationsManage,
        InstallationRead,
        InstallationManage,
        AuthManage,
        ConnectionRead,
        ConnectionManage,
        AuditRead,
        AuditExport,
        AuditManage,
    ];

    /// <summary>Permissions that can be exercised on a single project.</summary>
    public static readonly IReadOnlySet<string> ProjectScoped = new HashSet<string>(
        [
            ProjectRead,
            ProjectUpdate,
            ProjectArchive,
            ProjectRestore,
            ProjectMembersRead,
            ProjectMembersManage,
            ProjectOwnershipTransfer,
            ProjectExport,
            ProjectConnectionsRead,
            ProjectConnectionsManage,
            WorkflowRead,
            WorkflowExecute,
            ArtifactRead,
            ArtifactWrite,
            ApprovalReview,
            ReportingRead,
            ReportingGenerate,
            CalendarRead,
            CalendarWrite,
            CalendarManage,
            OperationsWorkWrite,
        ],
        StringComparer.Ordinal);

    /// <summary>
    /// Permissions that belong to the installation itself, not to an
    /// organization or project role. Only the installation owner has them.
    /// </summary>
    public static readonly IReadOnlySet<string> InstallationScoped = new HashSet<string>(
        [
            InstallationRead,
            InstallationManage,
            AuthManage,
            AuditRead,
            AuditExport,
            AuditManage,
        ],
        StringComparer.Ordinal);

    /// <summary>Permissions checked against an organization assignment only.</summary>
    public static readonly IReadOnlySet<string> OrganizationScoped = new HashSet<string>(
        [
            OrganizationRead,
            OrganizationUpdate,
            OrganizationMembersRead,
            OrganizationMembersManage,
            OrganizationOwnershipTransfer,
            OrganizationRemove,
            OrganizationServiceIdentitiesRead,
            OrganizationServiceIdentitiesManage,
            OrganizationAgentsRead,
            OrganizationAgentsManage,
            ReportingRead,
            ReportingManage,
            ReportingGenerate,
            CalendarRead,
            CalendarWrite,
            CalendarManage,
            CalendarConnectionsManage,
            OperationsRead,
            OperationsWrite,
            OperationsWorkAssign,
            OperationsDecisionReview,
            OperationsDefinitionsRead,
            OperationsDefinitionsManage,
            OperationsRulesRead,
            OperationsRulesManage,
            OperationsResourcesManage,
            OperationsReservationsWrite,
            OperationsIntegrationsManage,
            ProjectCreate,
        ],
        StringComparer.Ordinal);
}

/// <summary>The built-in role identifiers. The same identifiers work at organization and project scope.</summary>
public static class RbacRoles
{
    public const string Owner = "owner";
    public const string Administrator = "administrator";
    public const string Manager = "manager";
    public const string Contributor = "contributor";
    public const string Viewer = "viewer";

    public static readonly IReadOnlyList<string> All =
        [Owner, Administrator, Manager, Contributor, Viewer];

    private static readonly IReadOnlyDictionary<string, string> DisplayNames =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [Owner] = "Owner",
            [Administrator] = "Administrator",
            [Manager] = "Manager",
            [Contributor] = "Contributor",
            [Viewer] = "Viewer",
        };

    public static bool TryNormalize(string? value, out string role)
    {
        role = (value ?? string.Empty).Trim().ToLowerInvariant();
        return All.Contains(role, StringComparer.Ordinal);
    }

    public static string DisplayName(string role) =>
        DisplayNames.TryGetValue(role, out var name) ? name : role;
}

/// <summary>
/// Permission definitions separated from role definitions. A role contributes
/// permissions additively; no role has an explicit deny.
/// </summary>
public static class RbacCatalog
{
    private static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> RolePermissions =
        BuildRolePermissions();

    private static IReadOnlyDictionary<string, IReadOnlySet<string>> BuildRolePermissions()
    {
        var all = RbacPermissions.All.ToHashSet(StringComparer.Ordinal);
        var owner = all
            .Where(permission => !RbacPermissions.InstallationScoped.Contains(permission))
            .ToHashSet(StringComparer.Ordinal);
        var administrator = owner
            .Where(permission => permission != RbacPermissions.OrganizationOwnershipTransfer
                && permission != RbacPermissions.OrganizationRemove)
            .ToHashSet(StringComparer.Ordinal);
        var manager = new HashSet<string>(
            [
                RbacPermissions.OrganizationCreate,
                RbacPermissions.OrganizationRead,
                RbacPermissions.OrganizationMembersRead,
                RbacPermissions.ProjectCreate,
                RbacPermissions.ProjectRead,
                RbacPermissions.ProjectUpdate,
                RbacPermissions.ProjectArchive,
                RbacPermissions.ProjectRestore,
                RbacPermissions.ProjectMembersRead,
                RbacPermissions.ProjectMembersManage,
                RbacPermissions.ProjectExport,
                RbacPermissions.ProjectConnectionsRead,
                RbacPermissions.ProjectConnectionsManage,
                RbacPermissions.WorkflowRead,
                RbacPermissions.WorkflowWrite,
                RbacPermissions.WorkflowExecute,
                RbacPermissions.ArtifactRead,
                RbacPermissions.ArtifactWrite,
                RbacPermissions.ApprovalReview,
                RbacPermissions.ReportingRead,
                RbacPermissions.ReportingGenerate,
                RbacPermissions.ConnectionRead,
                RbacPermissions.ConnectionManage,
                RbacPermissions.OperationsRead,
                RbacPermissions.OperationsWrite,
                RbacPermissions.OperationsWorkWrite,
                RbacPermissions.OperationsWorkAssign,
                RbacPermissions.OperationsDecisionReview,
                RbacPermissions.OperationsDefinitionsRead,
                RbacPermissions.OperationsRulesRead,
                RbacPermissions.OperationsResourcesManage,
                RbacPermissions.OperationsReservationsWrite,
                RbacPermissions.CalendarRead,
                RbacPermissions.CalendarWrite,
                RbacPermissions.CalendarManage,
            ],
            StringComparer.Ordinal);
        var contributor = new HashSet<string>(
            [
                RbacPermissions.OrganizationCreate,
                RbacPermissions.OrganizationRead,
                RbacPermissions.ProjectRead,
                RbacPermissions.ProjectExport,
                RbacPermissions.ProjectConnectionsRead,
                RbacPermissions.WorkflowRead,
                RbacPermissions.WorkflowExecute,
                RbacPermissions.ArtifactRead,
                RbacPermissions.ArtifactWrite,
                RbacPermissions.ReportingRead,
                RbacPermissions.ReportingGenerate,
                RbacPermissions.ConnectionRead,
                RbacPermissions.ConnectionManage,
                RbacPermissions.OperationsRead,
                RbacPermissions.OperationsWorkWrite,
                RbacPermissions.CalendarRead,
                RbacPermissions.CalendarWrite,
            ],
            StringComparer.Ordinal);
        var viewer = new HashSet<string>(
            [
                RbacPermissions.OrganizationCreate,
                RbacPermissions.OrganizationRead,
                RbacPermissions.OrganizationMembersRead,
                RbacPermissions.ProjectRead,
                RbacPermissions.ProjectMembersRead,
                RbacPermissions.ProjectConnectionsRead,
                RbacPermissions.WorkflowRead,
                RbacPermissions.ArtifactRead,
                RbacPermissions.ReportingRead,
                RbacPermissions.ConnectionRead,
                RbacPermissions.OperationsRead,
                RbacPermissions.CalendarRead,
            ],
            StringComparer.Ordinal);
        return new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            [RbacRoles.Owner] = owner,
            [RbacRoles.Administrator] = administrator,
            [RbacRoles.Manager] = manager,
            [RbacRoles.Contributor] = contributor,
            [RbacRoles.Viewer] = viewer,
        };
    }

    public static IReadOnlySet<string> PermissionsForRole(string role) =>
        RolePermissions.TryGetValue(role, out var permissions)
            ? permissions
            : new HashSet<string>(StringComparer.Ordinal);

    public static IReadOnlySet<string> PermissionsForRoles(IEnumerable<string> roles)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var role in roles)
        {
            if (RbacRoles.TryNormalize(role, out var normalized))
            {
                foreach (var permission in PermissionsForRole(normalized))
                {
                    result.Add(permission);
                }
            }
        }

        return result;
    }

    public static IReadOnlyList<string> ValidateRoles(
        IReadOnlyList<string>? requested,
        bool requireAtLeastOne)
    {
        if (requested is null || requested.Count == 0)
        {
            if (requireAtLeastOne)
            {
                throw new ArgumentException("At least one role is required.");
            }

            return [];
        }

        var roles = new List<string>();
        foreach (var value in requested)
        {
            if (!RbacRoles.TryNormalize(value, out var role))
            {
                throw new ArgumentException(
                    $"Unknown role '{value}'. Built-in roles are "
                    + string.Join(", ", RbacRoles.All) + ".");
            }

            if (!roles.Contains(role, StringComparer.Ordinal))
            {
                roles.Add(role);
            }
        }

        return roles;
    }

    private static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> ScopePermissions =
        BuildScopePermissions();

    private static IReadOnlyDictionary<string, IReadOnlySet<string>> BuildScopePermissions()
    {
        var read = new HashSet<string>(
            [
                RbacPermissions.OrganizationRead,
                RbacPermissions.OrganizationMembersRead,
                RbacPermissions.OrganizationServiceIdentitiesRead,
                RbacPermissions.ProjectRead,
                RbacPermissions.ProjectMembersRead,
                RbacPermissions.ProjectConnectionsRead,
                RbacPermissions.WorkflowRead,
                RbacPermissions.ArtifactRead,
                RbacPermissions.ReportingRead,
                RbacPermissions.ConnectionRead,
                RbacPermissions.OperationsRead,
                RbacPermissions.OperationsDefinitionsRead,
                RbacPermissions.OperationsRulesRead,
            ],
            StringComparer.Ordinal);
        var run = new HashSet<string>(
            [
                RbacPermissions.ProjectCreate,
                RbacPermissions.ProjectUpdate,
                RbacPermissions.ProjectExport,
                RbacPermissions.WorkflowExecute,
                RbacPermissions.ArtifactWrite,
            ],
            StringComparer.Ordinal);
        var agent = new HashSet<string>(
            [
                RbacPermissions.WorkflowRead,
                RbacPermissions.WorkflowExecute,
                RbacPermissions.ProjectRead,
                RbacPermissions.ArtifactRead,
                RbacPermissions.ReportingRead,
            ],
            StringComparer.Ordinal);
        var approve = new HashSet<string>(
            [RbacPermissions.ApprovalReview],
            StringComparer.Ordinal);
        var admin = RbacPermissions.All
            .Where(permission => permission != RbacPermissions.AuditRead
                && permission != RbacPermissions.AuditExport
                && permission != RbacPermissions.AuditManage)
            .ToHashSet(StringComparer.Ordinal);
        return new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            ["read"] = read,
            ["run"] = run,
            ["agent"] = agent,
            ["approve"] = approve,
            ["admin"] = admin,
            ["audit-read"] = new HashSet<string>(
                [RbacPermissions.AuditRead],
                StringComparer.Ordinal),
            ["audit-export"] = new HashSet<string>(
                [RbacPermissions.AuditRead, RbacPermissions.AuditExport],
                StringComparer.Ordinal),
            ["audit-admin"] = new HashSet<string>(
                [
                    RbacPermissions.AuditRead,
                    RbacPermissions.AuditExport,
                    RbacPermissions.AuditManage,
                ],
                StringComparer.Ordinal),
        };
    }

    /// <summary>
    /// Permissions a credential's scopes allow. Scope checks narrow the role
    /// permissions; they never grant a permission the role does not have.
    /// </summary>
    public static IReadOnlySet<string> PermissionsForScopes(IEnumerable<string> scopes)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var scope in scopes)
        {
            if (ScopePermissions.TryGetValue(scope, out var permissions))
            {
                result.UnionWith(permissions);
            }
        }

        return result;
    }
}
