import { request } from './http';
import { setSessionScopes } from './session';
import type {
  ApiToken,
  CreatedToken,
  Device,
  Me,
  PairingGrant,
  TokenCreateRequest,
} from './types';

const scopesFromPermissions = (permissions: string[]): string[] => {
  const granted = new Set(permissions);
  const scopes = new Set<string>();
  const readPermissions = [
    'organization.read',
    'project.read',
    'workflow.read',
    'artifact.read',
    'connection.read',
    'installation.read',
    'audit.read',
  ];
  if (readPermissions.some((permission) => granted.has(permission))) {
    scopes.add('read');
  }
  const runPermissions = [
    'workflow.execute',
    'artifact.write',
    'project.create',
    'project.update',
    'project.archive',
    'project.restore',
    'project.export',
    'approval.review',
  ];
  if (runPermissions.some((permission) => granted.has(permission))) {
    scopes.add('run');
  }
  if (granted.has('approval.review')) {
    scopes.add('approve');
  }
  const adminPermissions = [
    'installation.manage',
    'auth.manage',
    'audit.manage',
    'connection.manage',
    'organization.update',
    'organization.members.manage',
    'organization.ownership.transfer',
    'organization.service_identities.manage',
    'project.members.manage',
    'project.ownership.transfer',
    'project.archive',
    'project.restore',
    'project.connections.manage',
  ];
  if (adminPermissions.some((permission) => granted.has(permission))) {
    scopes.add('admin');
  }
  if (granted.has('audit.read')) {
    scopes.add('audit-read');
  }
  if (granted.has('audit.export')) {
    scopes.add('audit-export');
  }
  if (granted.has('audit.manage')) {
    scopes.add('audit-admin');
  }
  return [...scopes];
};

const effectiveScopes = (identity: Me): string[] => {
  if (!Array.isArray(identity.permissions)) {
    return identity.scopes;
  }
  const credentialScopes = new Set(identity.scopes);
  const derived = scopesFromPermissions(identity.permissions);
  return derived.filter(
    (scope) => credentialScopes.has(scope) || credentialScopes.has('admin'),
  );
};

export const authApi = {
  me: async () => {
    const identity = await request<Me>('/api/auth/me');
    setSessionScopes(effectiveScopes(identity));
    return identity;
  },

  setup: (token: string, name: string, password: string) =>
    request<unknown>('/api/auth/setup', {
      method: 'POST',
      body: JSON.stringify({ token, name, password }),
    }),

  login: (name: string, password: string) =>
    request<Me>('/api/auth/login', {
      method: 'POST',
      body: JSON.stringify({ name, password }),
    }),

  logout: async () => {
    await request<void>('/api/auth/logout', { method: 'POST' });
    setSessionScopes(null);
  },

  changePassword: (currentPassword: string, newPassword: string) =>
    request<void>('/api/auth/password', {
      method: 'POST',
      body: JSON.stringify({ currentPassword, newPassword }),
    }),

  devices: () => request<Device[]>('/api/auth/devices'),

  revokeDevice: (id: string) =>
    request<void>(`/api/auth/devices/${encodeURIComponent(id)}`, { method: 'DELETE' }),

  tokens: () => request<ApiToken[]>('/api/auth/tokens'),

  createToken: (token: TokenCreateRequest) =>
    request<CreatedToken>('/api/auth/tokens', {
      method: 'POST',
      body: JSON.stringify(token),
    }),

  revokeToken: (id: string) =>
    request<void>(`/api/auth/tokens/${encodeURIComponent(id)}`, {
      method: 'DELETE',
    }),

  pairingCode: (scopes: string[]) =>
    request<PairingGrant>('/api/auth/pairing-codes', {
      method: 'POST',
      body: JSON.stringify({ scopes, deviceName: 'tablet' }),
    }),
};
