const permissionScopes: Record<string, string> = {
  'organization.read': 'read',
  'organization.members.read': 'read',
  'organization.service_identities.read': 'read',
  'organization.agents.read': 'read',
  'project.read': 'read',
  'project.members.read': 'read',
  'project.connections.read': 'read',
  'workflow.read': 'read',
  'workflow.write': 'admin',
  'artifact.read': 'read',
  'connection.read': 'read',
  'installation.read': 'read',
  'project.create': 'run',
  'project.update': 'run',
  'project.export': 'run',
  'workflow.execute': 'run',
  'artifact.write': 'run',
  'approval.review': 'approve',
  'operations.read': 'read',
  'operations.definitions.read': 'read',
  'operations.rules.read': 'read',
  'operations.rules.manage': 'admin',
  'operations.resources.manage': 'admin',
  'operations.reservations.write': 'admin',
  'operations.integrations.manage': 'admin',
  'operations.write': 'admin',
  'operations.work.write': 'admin',
  'operations.work.assign': 'admin',
  'operations.decision.review': 'admin',
  'operations.definitions.manage': 'admin',
  'reporting.read': 'read',
  'reporting.manage': 'admin',
  'reporting.generate': 'run',
  'calendar.read': 'read',
  'calendar.write': 'admin',
  'calendar.manage': 'admin',
  'calendar.connections.manage': 'admin',
  'organization.create': 'admin',
  'organization.remove': 'admin',
  'organization.update': 'admin',
  'organization.members.manage': 'admin',
  'organization.ownership.transfer': 'admin',
  'organization.service_identities.manage': 'admin',
  'organization.agents.manage': 'admin',
  'project.archive': 'admin',
  'project.restore': 'admin',
  'project.members.manage': 'admin',
  'project.ownership.transfer': 'admin',
  'project.connections.manage': 'admin',
  'connection.manage': 'admin',
  'installation.manage': 'admin',
  'auth.manage': 'admin',
  'audit.manage': 'audit-admin',
  'audit.read': 'audit-read',
  'audit.export': 'audit-export',
};

export const permissionScope = (permission: string) =>
  permissionScopes[permission] ?? null;

/**
 * Mirrors the backend credential-scope gate. Admin covers ordinary scopes,
 * but audit scopes stay separate and follow their own hierarchy.
 */
export const credentialAllowsScope = (
  scopes: string[] | null,
  scope: string,
) => {
  if (scopes === null) {
    return false;
  }
  if (scopes.includes(scope)) {
    return true;
  }
  if (scope === 'audit-read') {
    return scopes.includes('audit-export') || scopes.includes('audit-admin');
  }
  if (scope === 'audit-export') {
    return scopes.includes('audit-admin');
  }
  if (scope === 'audit-admin') {
    return false;
  }
  return scope !== 'admin' && scopes.includes('admin');
};

/**
 * Checks a RBAC permission and the credential scope the API still requires.
 * When the API does not return permissions, use the legacy scope fallback.
 */
export const hasPermission = (
  permissions: string[] | null | undefined,
  scopes: string[] | null,
  permission: string,
  fallbackScope?: string,
) => {
  if (Array.isArray(permissions)) {
    const required = permissionScope(permission);
    return (
      permissions.includes(permission) &&
      required !== null &&
      credentialAllowsScope(scopes, required)
    );
  }
  const fallback = fallbackScope ?? permissionScope(permission);
  return fallback !== null && credentialAllowsScope(scopes, fallback);
};

export const permissionRequiredText = (
  action: string,
  permission: string,
  permissions: string[] | null | undefined,
) =>
  Array.isArray(permissions) && !permissions.includes(permission)
    ? `${action} needs the ${permission} permission.`
    : null;

/** Self-service routes need a human principal and the legacy admin scope. */
export const canUseSelfService = (
  principalType: string | undefined,
  scopes: string[] | null,
) => principalType !== 'service' && credentialAllowsScope(scopes, 'admin');
