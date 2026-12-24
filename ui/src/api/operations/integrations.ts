import { request, requestDetailed } from '../http';

import { newIdempotencyKey, post } from './shared';

export type IntegrationConnection = {
  organizationId: string;
  connectionId: string;
  name: string;
  adapterKind: string;
  status: string;
  secretReference: string;
  configJson: string;
  version: number;
  createdAt: string;
  updatedAt: string;
};

export type IntegrationGrant = {
  organizationId: string;
  grantId: string;
  connectionId: string;
  granteeType: string;
  granteeId: string;
  operationsJson: string;
  status: string;
  version: number;
  createdAt: string;
  updatedAt: string;
};

export type IntegrationEndpoint = {
  organizationId: string;
  endpointId: string;
  connectionId: string;
  name: string;
  mappingType: string;
  mappingConfigJson: string;
  status: string;
  maxBodyBytes: number;
  rateLimitPerMinute: number;
  replayWindowSeconds: number;
  version: number;
  createdAt: string;
  updatedAt: string;
};

export type IntegrationReceipt = {
  organizationId: string;
  receiptId: string;
  endpointId: string;
  connectionId: string;
  providerEventId?: string | null;
  status: string;
  reasonCode?: string | null;
  dedupeKey?: string | null;
  payloadHash?: string | null;
  payloadBytes: number;
  receivedAt: string;
};

export type IntegrationAction = {
  organizationId: string;
  actionId: string;
  connectionId: string;
  operation: string;
  ruleId?: string | null;
  sourceEventId?: string | null;
  sourceType: string;
  sourceId: string;
  targetJson: string;
  requestJson: string;
  idempotencyKey: string;
  status: string;
  attempts: number;
  timeoutSeconds: number;
  leaseOwner?: string | null;
  leaseExpiresAt?: string | null;
  nextAttemptAt?: string | null;
  lastErrorCode?: string | null;
  lastError?: string | null;
  externalId?: string | null;
  externalFreshnessAt?: string | null;
  responseJson?: string | null;
  exceptionWorkItemId?: string | null;
  createdAt: string;
  updatedAt: string;
  completedAt?: string | null;
};

export type IntegrationException = {
  organizationId: string;
  exceptionId: string;
  actionId: string;
  connectionId: string;
  workItemId: string;
  status: string;
  reasonCode: string;
  detail: string;
  resolutionNote?: string | null;
  createdAt: string;
  updatedAt: string;
  resolvedAt?: string | null;
};

export type IntegrationOverview = {
  connections: IntegrationConnection[];
  grants: IntegrationGrant[];
  endpoints: IntegrationEndpoint[];
  actions: IntegrationAction[];
  exceptions: IntegrationException[];
  receipts: IntegrationReceipt[];
  asOf: string;
};

export type IntegrationConnectionWriteRequest = {
  name?: string;
  adapterKind?: string;
  secretReference?: string;
  status?: string;
  config?: Record<string, string>;
};

export type IntegrationGrantWriteRequest = {
  granteeType?: string;
  granteeId?: string;
  operations?: string[];
  status?: string;
};

export type IntegrationEndpointWriteRequest = {
  connectionId?: string;
  name?: string;
  mappingType?: string;
  mappingConfig?: Record<string, string>;
  status?: string;
  maxBodyBytes?: number;
  rateLimitPerMinute?: number;
  replayWindowSeconds?: number;
};

export type IntegrationActionEnqueueRequest = {
  connectionId: string;
  operation: string;
  ruleId?: string;
  idempotencyKey: string;
  payload?: Record<string, unknown>;
};

export const integrationsApi = {
  integrations: () =>
    request<IntegrationOverview>('/api/operations/integrations'),

  createIntegrationConnection: (body: IntegrationConnectionWriteRequest) =>
    post<IntegrationConnection>(
      '/api/operations/integrations/connections',
      body,
      'integration-connection',
    ),

  updateIntegrationConnection: async (
    connectionId: string,
    body: IntegrationConnectionWriteRequest,
  ) => {
    const { etag } = await requestDetailed<{
      connection: IntegrationConnection;
      grants: IntegrationGrant[];
    }>(`/api/operations/integrations/connections/${encodeURIComponent(connectionId)}`);
    return request<IntegrationConnection>(
      `/api/operations/integrations/connections/${encodeURIComponent(connectionId)}`,
      {
        method: 'PATCH',
        headers: {
          'Idempotency-Key': newIdempotencyKey('integration-connection'),
          ...(etag ? { 'If-Match': etag } : {}),
        },
        body: JSON.stringify(body),
      },
    );
  },

  createIntegrationGrant: (connectionId: string, body: IntegrationGrantWriteRequest) =>
    post<IntegrationGrant>(
      `/api/operations/integrations/connections/${encodeURIComponent(connectionId)}/grants`,
      body,
      'integration-grant',
    ),

  updateIntegrationGrant: (grantId: string, body: IntegrationGrantWriteRequest) =>
    request<IntegrationGrant>(
      `/api/operations/integrations/grants/${encodeURIComponent(grantId)}`,
      {
        method: 'PATCH',
        headers: { 'Idempotency-Key': newIdempotencyKey('integration-grant') },
        body: JSON.stringify(body),
      },
    ),

  createIntegrationEndpoint: (body: IntegrationEndpointWriteRequest) =>
    post<IntegrationEndpoint>(
      '/api/operations/integrations/endpoints',
      body,
      'integration-endpoint',
    ),

  updateIntegrationEndpoint: (endpointId: string, body: IntegrationEndpointWriteRequest) =>
    request<IntegrationEndpoint>(
      `/api/operations/integrations/endpoints/${encodeURIComponent(endpointId)}`,
      {
        method: 'PATCH',
        headers: { 'Idempotency-Key': newIdempotencyKey('integration-endpoint') },
        body: JSON.stringify(body),
      },
    ),

  enqueueIntegrationAction: (body: IntegrationActionEnqueueRequest) => {
    const key = newIdempotencyKey('integration-action');
    return request<IntegrationAction>('/api/operations/integrations/actions', {
      method: 'POST',
      headers: { 'Idempotency-Key': key },
      body: JSON.stringify({ ...body, idempotencyKey: body.idempotencyKey || key }),
    });
  },

  retryIntegrationAction: (actionId: string) =>
    request<IntegrationAction>(
      `/api/operations/integrations/actions/${encodeURIComponent(actionId)}/retry`,
      {
        method: 'POST',
        headers: { 'Idempotency-Key': newIdempotencyKey('integration-action-retry') },
        body: JSON.stringify({}),
      },
    ),

  resolveIntegrationException: (exceptionId: string, resolutionNote: string) =>
    request<IntegrationException>(
      `/api/operations/integrations/exceptions/${encodeURIComponent(exceptionId)}/resolve`,
      {
        method: 'POST',
        headers: { 'Idempotency-Key': newIdempotencyKey('integration-exception') },
        body: JSON.stringify({ resolutionNote }),
      },
    ),
};
