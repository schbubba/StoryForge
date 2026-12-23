import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { MemoryRouter } from 'react-router-dom';
import { reply } from '../test/reply';
import { OperationsIntegrationsPage } from './OperationsIntegrationsPage';

afterEach(() => vi.unstubAllGlobals());

const identity = {
  mode: 'Local',
  actor: 'owner',
  scopes: ['read', 'admin'],
  kind: 'owner',
  userId: 'user_owner',
  displayName: 'Owner',
  principalType: 'human',
  activeOrganizationId: 'org_1',
  permissions: ['operations.read', 'operations.integrations.manage'],
};

const overview = {
  asOf: '2026-12-23T10:00:00Z',
  connections: [
    {
      organizationId: 'org_1',
      connectionId: 'conn_1',
      name: 'Notify webhook',
      adapterKind: 'signed_webhook',
      status: 'active',
      secretReference: 'vault://integrations/notify',
      configJson: '{"endpointUrl":"https://example.test/hook"}',
      version: 1,
      createdAt: '2026-12-23T09:00:00Z',
      updatedAt: '2026-12-23T09:00:00Z',
    },
  ],
  grants: [
    {
      organizationId: 'org_1',
      grantId: 'grant_1',
      connectionId: 'conn_1',
      granteeType: 'rule',
      granteeId: 'rule_1',
      operationsJson: '["notification.deliver"]',
      status: 'active',
      version: 1,
      createdAt: '2026-12-23T09:00:00Z',
      updatedAt: '2026-12-23T09:00:00Z',
    },
  ],
  endpoints: [
    {
      organizationId: 'org_1',
      endpointId: 'inend_1',
      connectionId: 'conn_1',
      name: 'Orders intake',
      mappingType: 'work_item.create',
      mappingConfigJson: '{"priority":"high","kind":"task"}',
      status: 'active',
      maxBodyBytes: 16384,
      rateLimitPerMinute: 60,
      replayWindowSeconds: 300,
      version: 1,
      createdAt: '2026-12-23T09:00:00Z',
      updatedAt: '2026-12-23T09:00:00Z',
    },
  ],
  actions: [
    {
      organizationId: 'org_1',
      actionId: 'iact_1',
      connectionId: 'conn_1',
      operation: 'notification.deliver',
      ruleId: 'rule_1',
      sourceEventId: 'evt_1',
      sourceType: 'business_event',
      sourceId: 'wi_1',
      targetJson: '{}',
      requestJson: '{}',
      idempotencyKey: 'notif:overdue:work_item:wi_1',
      status: 'failed',
      attempts: 3,
      timeoutSeconds: 15,
      lastErrorCode: 'provider.unavailable',
      lastError: 'Provider returned HTTP 503.',
      createdAt: '2026-12-23T09:00:00Z',
      updatedAt: '2026-12-23T09:05:00Z',
    },
  ],
  exceptions: [
    {
      organizationId: 'org_1',
      exceptionId: 'iexc_1',
      actionId: 'iact_2',
      connectionId: 'conn_1',
      workItemId: 'wi_exc_1',
      status: 'open',
      reasonCode: 'timeout',
      detail: 'The provider outcome is unknown after timeout.',
      createdAt: '2026-12-23T09:00:00Z',
      updatedAt: '2026-12-23T09:00:00Z',
    },
  ],
  receipts: [
    {
      organizationId: 'org_1',
      receiptId: 'inrcpt_1',
      endpointId: 'inend_1',
      connectionId: 'conn_1',
      providerEventId: 'evt_provider_1',
      status: 'accepted',
      payloadBytes: 12,
      receivedAt: '2026-12-23T09:00:00Z',
    },
  ],
};

describe('OperationsIntegrationsPage', () => {
  it('shows vault references, connections, grants, endpoints, actions and exceptions', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
        if (url === '/api/auth/me') {
          return Promise.resolve(reply(identity));
        }
        if (url === '/api/operations/integrations') {
          return Promise.resolve(reply(overview));
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      }),
    );

    render(
      <MemoryRouter>
        <OperationsIntegrationsPage />
      </MemoryRouter>,
    );

    expect(await screen.findByRole('heading', { name: 'Integrations' })).toBeInTheDocument();
    expect(await screen.findByText('Notify webhook')).toBeInTheDocument();
    expect(await screen.findByText('vault://integrations/notify')).toBeInTheDocument();
    expect(screen.getByText('Orders intake')).toBeInTheDocument();
    expect(screen.getByText('iact_1')).toBeInTheDocument();
    expect(screen.getByText(/The provider outcome is unknown/)).toBeInTheDocument();
    expect(screen.getByText(/Secret values are never shown/)).toBeInTheDocument();
    expect(screen.queryByText(/super-secret/)).not.toBeInTheDocument();
  });

  it('lets a human retry a failed action and resolve an exception', async () => {
    const calls: { url: string; method: string }[] = [];
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        calls.push({ url, method });
        if (url === '/api/auth/me') {
          return Promise.resolve(reply(identity));
        }
        if (url === '/api/operations/integrations') {
          return Promise.resolve(reply(overview));
        }
        if (url === '/api/operations/integrations/actions/iact_1/retry' && method === 'POST') {
          return Promise.resolve(reply({ ...overview.actions[0], status: 'pending' }));
        }
        if (
          url === '/api/operations/integrations/exceptions/iexc_1/resolve' &&
          method === 'POST'
        ) {
          return Promise.resolve(
            reply({ ...overview.exceptions[0], status: 'resolved', resolutionNote: 'Checked' }),
          );
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      }),
    );

    render(
      <MemoryRouter>
        <OperationsIntegrationsPage />
      </MemoryRouter>,
    );

    const user = userEvent.setup();
    const retry = await screen.findByRole('button', { name: 'Retry' });
    await user.click(retry);
    expect(await screen.findByText('Action queued for retry.')).toBeInTheDocument();
    expect(calls.some((call) => call.url.endsWith('/actions/iact_1/retry'))).toBe(true);

    await user.type(screen.getByLabelText('Resolution note for iexc_1'), 'Checked');
    await user.click(screen.getByRole('button', { name: 'Resolve' }));
    expect(await screen.findByText('Exception resolved.')).toBeInTheDocument();
    expect(calls.some((call) => call.url.endsWith('/exceptions/iexc_1/resolve'))).toBe(true);
  });

  it('denies access without the integrations permission', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
        if (url === '/api/auth/me') {
          return Promise.resolve(reply({ ...identity, permissions: ['operations.read'] }));
        }
        return Promise.resolve(reply({ items: [] }));
      }),
    );

    render(
      <MemoryRouter>
        <OperationsIntegrationsPage />
      </MemoryRouter>,
    );

    expect(
      await screen.findByText(/Integrations need the operations.integrations.manage permission/),
    ).toBeInTheDocument();
  });
});
