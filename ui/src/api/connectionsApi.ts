import { request } from './http';
import type {
  Connection,
  ConnectionCreateRequest,
  ConnectionCredentialStatus,
  ConnectionGrantRequest,
  ConnectionList,
  ConnectionUpdateRequest,
  ProjectConnectionGrant,
  ProjectConnectionGrantList,
  ProviderCredentialStatus,
  ProviderModel,
  ProviderModelList,
  ProviderSettings,
  ProviderSettingsList,
  ProviderUpdateRequest,
  ProviderVerification,
} from './types';

export const connectionsApi = {
  listProviders: () =>
    request<ProviderSettingsList>('/api/settings/providers'),

  verifyProvider: (providerId: string, baseUrl?: string) => {
    const endpoint = baseUrl?.trim();
    return request<ProviderVerification>(
      `/api/settings/providers/${encodeURIComponent(providerId)}/verify`,
      {
        method: 'POST',
        ...(endpoint ? { body: JSON.stringify({ baseUrl: endpoint }) } : {}),
      },
    );
  },

  updateProvider: (providerId: string, update: ProviderUpdateRequest) =>
    request<ProviderSettings>(
      `/api/settings/providers/${encodeURIComponent(providerId)}`,
      { method: 'PATCH', body: JSON.stringify(update) },
    ),

  updateProviderCredential: (providerId: string, apiKey: string | null) =>
    request<ProviderCredentialStatus>(
      `/api/settings/providers/${encodeURIComponent(providerId)}/credential`,
      { method: 'PUT', body: JSON.stringify({ apiKey }) },
    ),

  listProviderModels: (providerId: string) =>
    request<ProviderModelList>(
      `/api/settings/providers/${encodeURIComponent(providerId)}/models`,
    ),

  loadProviderModel: (providerId: string, modelId: string) =>
    request<ProviderModel>(
      `/api/settings/providers/${encodeURIComponent(
        providerId,
      )}/models/${encodeURIComponent(modelId)}/load`,
      { method: 'POST' },
    ),

  unloadProviderModel: (providerId: string, modelId: string) =>
    request<ProviderModel>(
      `/api/settings/providers/${encodeURIComponent(
        providerId,
      )}/models/${encodeURIComponent(modelId)}/unload`,
      { method: 'POST' },
    ),

  listConnections: () => request<ConnectionList>('/api/connections'),

  createConnection: (connection: ConnectionCreateRequest) =>
    request<Connection>('/api/connections', {
      method: 'POST',
      body: JSON.stringify(connection),
    }),

  updateConnection: (
    connectionId: string,
    update: ConnectionUpdateRequest,
  ) =>
    request<Connection>(
      `/api/connections/${encodeURIComponent(connectionId)}`,
      { method: 'PATCH', body: JSON.stringify(update) },
    ),

  updateConnectionCredential: (
    connectionId: string,
    apiKey: string | null,
  ) =>
    request<ConnectionCredentialStatus>(
      `/api/connections/${encodeURIComponent(connectionId)}/credential`,
      { method: 'PUT', body: JSON.stringify({ apiKey }) },
    ),

  verifyConnection: (connectionId: string) =>
    request<Connection>(
      `/api/connections/${encodeURIComponent(connectionId)}/verify`,
      { method: 'POST' },
    ),

  listProjectConnections: (projectId: string) =>
    request<ProjectConnectionGrantList>(
      `/api/projects/${encodeURIComponent(projectId)}/connections`,
    ),

  grantProjectConnection: (
    projectId: string,
    connectionId: string,
    grant: ConnectionGrantRequest,
  ) =>
    request<ProjectConnectionGrant>(
      `/api/projects/${encodeURIComponent(projectId)}/connections/` +
        encodeURIComponent(connectionId),
      { method: 'PUT', body: JSON.stringify(grant) },
    ),

  revokeProjectConnectionGrant: (projectId: string, connectionId: string) =>
    request<void>(
      `/api/projects/${encodeURIComponent(projectId)}/connections/` +
        encodeURIComponent(connectionId),
      { method: 'DELETE' },
    ),
};
