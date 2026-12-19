export const adminPermissionText = (
  action: string,
  scopes: string[] | null,
  permission?: string,
  permissions?: string[] | null,
) =>
  permission &&
  Array.isArray(permissions) &&
  !permissions.includes(permission)
    ? `${action} needs the ${permission} permission.`
    : `${action} needs the admin scope. This session has: ${
        scopes?.join(', ') || 'unknown scopes'
      }.`;

export const modelStateLabel = (state: string) => {
  switch (state) {
    case 'not_loaded':
      return 'Not loaded';
    case 'loading':
      return 'Loading';
    case 'loaded':
      return 'Loaded';
    case 'unloading':
      return 'Unloading';
    case 'unmanaged':
      return 'Unmanaged';
    case 'error':
      return 'Error';
    default:
      return 'Unknown';
  }
};

/**
 * Shows only the protocol, host and path of an endpoint. Any user information,
 * query or fragment that could carry a secret is left out.
 */
export const safeEndpointLabel = (value: string) => {
  try {
    const url = new URL(value);
    if (url.protocol !== 'http:' && url.protocol !== 'https:') {
      return 'Configured endpoint';
    }
    const path = url.pathname === '/' ? '' : url.pathname;
    return `${url.protocol}//${url.host}${path}`;
  } catch {
    return 'Configured endpoint';
  }
};

export const hostSecurityModeLabel = (mode: string) =>
  mode === 'network' ? 'Network' : 'Local';
