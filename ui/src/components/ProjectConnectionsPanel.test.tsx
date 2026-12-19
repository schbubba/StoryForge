import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { reply } from '../test/reply';
import { SessionPermissionsProvider } from '../lib/sessionPermissions';
import { ProjectConnectionsPanel } from './ProjectConnectionsPanel';

function connection(overrides: Record<string, unknown> = {}) {
  return {
    connectionId: 'conn-inference',
    ownerUserId: 'user_1',
    serviceKind: 'inference:openai',
    label: 'Work account',
    accountLabel: 'Studio',
    status: 'active',
    secretSet: true,
    verifiedAt: null,
    createdAt: '2026-12-14T00:00:00Z',
    updatedAt: '2026-12-14T00:00:00Z',
    verification: null,
    ...overrides,
  };
}

function grant(overrides: Record<string, unknown> = {}) {
  return {
    grantId: 'grant-1',
    projectId: 'project_1',
    connectionId: 'conn-inference',
    serviceKind: 'inference:openai',
    label: 'Work account',
    connectionStatus: 'active',
    operations: ['chat', 'list_models', 'health'],
    isDefault: false,
    grantedByUserId: 'user_1',
    createdAt: '2026-12-14T00:00:00Z',
    ...overrides,
  };
}

function renderPanel(
  scopes = ['read', 'admin'],
  permissions: string[] | null = null,
) {
  return render(
    <MemoryRouter>
      <SessionPermissionsProvider identity={{ actor: 'owner', scopes, permissions: permissions ?? undefined }}>
        <ProjectConnectionsPanel projectId="project_1" />
      </SessionPermissionsProvider>
    </MemoryRouter>,
  );
}

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('ProjectConnectionsPanel', () => {
  it('edits operations and default, grants another connection and revokes a grant', async () => {
    const requests: Array<{ url: string; method: string; body: unknown }> = [];
    const mediaConnection = connection({
      connectionId: 'conn-media',
      serviceKind: 'media:image',
      label: 'Image account',
    });
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        if (url === '/api/projects/project_1/connections' && method === 'GET') {
          return Promise.resolve(reply({ grants: [grant()] }));
        }
        if (url === '/api/connections' && method === 'GET') {
          return Promise.resolve(
            reply({ connections: [connection(), mediaConnection] }),
          );
        }
        if (
          url === '/api/projects/project_1/connections/conn-inference' &&
          method === 'PUT'
        ) {
          const body = JSON.parse(String(init?.body));
          requests.push({ url, method, body });
          return Promise.resolve(
            reply(
              grant({
                operations: body.operations,
                isDefault: body.default,
              }),
            ),
          );
        }
        if (
          url === '/api/projects/project_1/connections/conn-media' &&
          method === 'PUT'
        ) {
          const body = JSON.parse(String(init?.body));
          requests.push({ url, method, body });
          return Promise.resolve(
            reply(
              grant({
                grantId: 'grant-2',
                connectionId: 'conn-media',
                serviceKind: 'media:image',
                label: 'Image account',
                operations: body.operations,
                isDefault: body.default,
              }),
            ),
          );
        }
        if (
          (url === '/api/projects/project_1/connections/conn-inference' ||
            url === '/api/projects/project_1/connections/conn-media') &&
          method === 'DELETE'
        ) {
          requests.push({ url, method, body: null });
          return Promise.resolve(new Response(null, { status: 204 }));
        }
        return Promise.reject(new Error(`Unexpected request: ${method} ${url}`));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderPanel();
    const card = (
      await screen.findByRole('heading', { name: 'Work account' })
    ).closest('article') as HTMLElement;

    expect(within(card).getByLabelText('chat for conn-inference')).toBeChecked();
    expect(
      within(card).getByLabelText('health for conn-inference'),
    ).toBeChecked();
    await userEvent.click(
      within(card).getByLabelText('health for conn-inference'),
    );
    await userEvent.click(
      within(card).getByLabelText('Set conn-inference as project default'),
    );
    await userEvent.click(
      within(card).getByRole('button', { name: 'Save grant for conn-inference' }),
    );

    await waitFor(() => expect(requests).toHaveLength(1));
    expect(requests[0]).toEqual({
      url: '/api/projects/project_1/connections/conn-inference',
      method: 'PUT',
      body: { operations: ['chat', 'list_models'], default: true },
    });
    expect(
      await within(card).findByText('Project default'),
    ).toBeInTheDocument();

    const connectionSelect = screen.getByLabelText('Connection');
    expect(
      within(connectionSelect).queryByRole('option', {
        name: /Work account/,
      }),
    ).not.toBeInTheDocument();
    await userEvent.selectOptions(connectionSelect, 'conn-media');
    const grantForm = screen
      .getByRole('button', { name: 'Grant connection' })
      .closest('form') as HTMLElement;
    await userEvent.click(
      within(grantForm).getByLabelText('Set new grant as project default'),
    );
    await userEvent.click(
      screen.getByRole('button', { name: 'Grant connection' }),
    );

    await waitFor(() => expect(requests).toHaveLength(2));
    expect(requests[1]).toEqual({
      url: '/api/projects/project_1/connections/conn-media',
      method: 'PUT',
      body: { operations: ['generate'], default: true },
    });
    expect(
      await screen.findByRole('heading', { name: 'Image account' }),
    ).toBeInTheDocument();

    const mediaCard = screen
      .getByRole('heading', { name: 'Image account' })
      .closest('article') as HTMLElement;
    await userEvent.click(
      within(mediaCard).getByRole('button', {
        name: 'Revoke grant for conn-media',
      }),
    );
    await waitFor(() => expect(requests).toHaveLength(3));
    expect(requests[2]).toEqual({
      url: '/api/projects/project_1/connections/conn-media',
      method: 'DELETE',
      body: null,
    });
    await waitFor(() =>
      expect(
        screen.queryByRole('heading', { name: 'Image account' }),
      ).not.toBeInTheDocument(),
    );
    expect(
      await screen.findByText('Grant for Image account revoked.'),
    ).toBeInTheDocument();
  });

  it('clears a project default when the default checkbox is unchecked', async () => {
    const bodies: unknown[] = [];
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/projects/project_1/connections' && (!init || !init.method)) {
          return Promise.resolve(
            reply({ grants: [grant({ isDefault: true })] }),
          );
        }
        if (url === '/api/connections' && (!init || !init.method)) {
          return Promise.resolve(reply({ connections: [connection()] }));
        }
        if (
          url === '/api/projects/project_1/connections/conn-inference' &&
          init?.method === 'PUT'
        ) {
          const body = JSON.parse(String(init.body));
          bodies.push(body);
          return Promise.resolve(
            reply(grant({ operations: body.operations, isDefault: body.default })),
          );
        }
        return Promise.reject(new Error(`Unexpected request: ${url}`));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderPanel();
    const card = (
      await screen.findByRole('heading', { name: 'Work account' })
    ).closest('article') as HTMLElement;
    expect(within(card).getByText('Project default')).toBeInTheDocument();
    await userEvent.click(
      within(card).getByLabelText('Set conn-inference as project default'),
    );
    await userEvent.click(
      within(card).getByRole('button', { name: 'Save grant for conn-inference' }),
    );

    await waitFor(() => expect(bodies).toHaveLength(1));
    expect(bodies[0]).toEqual({
      operations: ['chat', 'list_models', 'health'],
      default: false,
    });
    await waitFor(() =>
      expect(within(card).queryByText('Project default')).not.toBeInTheDocument(),
    );
  });

  it('shows read-only grants without the admin scope', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/projects/project_1/connections') {
        return Promise.resolve(
          reply({ grants: [grant({ isDefault: true })] }),
        );
      }
      if (url === '/api/connections') {
        return Promise.resolve(reply({ connections: [connection()] }));
      }
      return Promise.reject(new Error(`Unexpected request: ${url}`));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPanel(['read']);
    const card = (
      await screen.findByRole('heading', { name: 'Work account' })
    ).closest('article') as HTMLElement;

    expect(within(card).getAllByText('Project default').length).toBeGreaterThan(0);
    expect(
      within(card).getByText('chat, list_models, health'),
    ).toBeInTheDocument();
    expect(
      within(card).queryByRole('button', {
        name: 'Save grant for conn-inference',
      }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Grant connection' }),
    ).not.toBeInTheDocument();
    expect(
      screen.getByText(
        'Changing project connections needs the admin scope. This session has: read.',
      ),
    ).toBeInTheDocument();
  });

  it('uses project permissions instead of the derived admin scope', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/projects/project_1/connections') {
        return Promise.resolve(reply({ grants: [grant()] }));
      }
      if (url === '/api/connections') {
        return Promise.resolve(reply({ connections: [connection()] }));
      }
      return Promise.reject(new Error(`Unexpected request: ${url}`));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPanel(['read', 'run', 'admin'], ['project.connections.read']);
    const card = (
      await screen.findByRole('heading', { name: 'Work account' })
    ).closest('article') as HTMLElement;

    expect(
      within(card).queryByRole('button', {
        name: 'Save grant for conn-inference',
      }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Grant connection' }),
    ).not.toBeInTheDocument();
  });

  it('requires the admin credential scope even when the permission is present', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/projects/project_1/connections') {
        return Promise.resolve(reply({ grants: [grant()] }));
      }
      if (url === '/api/connections') {
        return Promise.resolve(reply({ connections: [connection()] }));
      }
      return Promise.reject(new Error(`Unexpected request: ${url}`));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPanel(['read'], ['project.connections.manage']);
    await screen.findByRole('heading', { name: 'Work account' });

    expect(
      screen.queryByRole('button', { name: 'Grant connection' }),
    ).not.toBeInTheDocument();
    expect(
      screen.getByText(
        'Changing project connections needs the admin scope. This session has: read.',
      ),
    ).toBeInTheDocument();
  });

  it('shows a grant error with its request id', async () => {
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/projects/project_1/connections' && (!init || !init.method)) {
          return Promise.resolve(reply({ grants: [grant()] }));
        }
        if (url === '/api/connections' && (!init || !init.method)) {
          return Promise.resolve(reply({ connections: [connection()] }));
        }
        if (
          url === '/api/projects/project_1/connections/conn-inference' &&
          init?.method === 'PUT'
        ) {
          return Promise.resolve(
            reply(
              { error: 'The connection is disabled.' },
              409,
              { 'X-Request-Id': 'req_grant' },
            ),
          );
        }
        return Promise.reject(new Error(`Unexpected request: ${url}`));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderPanel();
    const card = (
      await screen.findByRole('heading', { name: 'Work account' })
    ).closest('article') as HTMLElement;
    await userEvent.click(
      within(card).getByRole('button', { name: 'Save grant for conn-inference' }),
    );

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Project connection action failed');
    expect(alert).toHaveTextContent('The connection is disabled.');
    expect(alert).toHaveTextContent('req_grant');
  });
});
