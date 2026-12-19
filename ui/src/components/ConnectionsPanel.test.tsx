import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { reply } from '../test/reply';
import { SessionPermissionsProvider } from '../lib/sessionPermissions';
import { ConnectionsPanel } from './ConnectionsPanel';

const secret = 'sk-connection-secret-value';

function connection(overrides: Record<string, unknown> = {}) {
  return {
    connectionId: 'conn-user',
    ownerUserId: 'user_1',
    serviceKind: 'inference:openai',
    label: 'Work account',
    accountLabel: 'Studio',
    status: 'active',
    secretSet: false,
    verifiedAt: null,
    createdAt: '2026-12-14T00:00:00Z',
    updatedAt: '2026-12-14T00:00:00Z',
    verification: null,
    ...overrides,
  };
}

function renderPanel(scopes = ['read', 'admin']) {
  return render(
    <SessionPermissionsProvider identity={{ actor: 'owner', scopes }}>
      <ConnectionsPanel />
    </SessionPermissionsProvider>,
  );
}

function connectionsSection() {
  const heading = screen.getByRole('heading', { name: 'Connections' });
  return heading.closest('section') as HTMLElement;
}

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('ConnectionsPanel', () => {
  it('shows installation defaults read-only and shows only credential state', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/connections') {
        return Promise.resolve(
          reply({
            connections: [
              connection({
                connectionId: 'default-openai',
                ownerUserId: null,
                label: 'Host OpenAI',
                accountLabel: 'Host account',
                secretSet: true,
                apiKey: 'fixture-secret-not-real',
              }),
              connection(),
            ],
          }),
        );
      }
      return Promise.reject(new Error(`Unexpected request: ${url}`));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPanel();
    const section = await waitFor(connectionsSection);

    const defaultCard = (
      await within(section).findByRole('heading', { name: 'Host OpenAI' })
    ).closest('article') as HTMLElement;
    expect(within(defaultCard).getByText('Installation default')).toBeInTheDocument();
    expect(within(defaultCard).getByText('Read-only')).toBeInTheDocument();
    expect(within(defaultCard).getByText('Credential set')).toBeInTheDocument();
    expect(
      within(defaultCard).getByText(/managed through provider settings/),
    ).toBeInTheDocument();
    expect(within(defaultCard).queryByRole('textbox')).not.toBeInTheDocument();
    expect(within(defaultCard).queryByRole('button')).not.toBeInTheDocument();

    const userCard = (
      await within(section).findByRole('heading', { name: 'Work account' })
    ).closest('article') as HTMLElement;
    expect(within(userCard).getByText('Credential not set')).toBeInTheDocument();
    expect(
      within(userCard).getByLabelText('New API key for conn-user'),
    ).toHaveAttribute('type', 'password');
    expect(
      within(userCard).getByRole('button', {
        name: 'Save details for conn-user',
      }),
    ).toBeInTheDocument();
    expect(document.body.textContent).not.toContain('fixture-secret-not-real');
  });

  it('creates a connection with metadata only', async () => {
    const bodies: unknown[] = [];
    const created = connection({
      connectionId: 'conn-image',
      serviceKind: 'media:image',
      label: 'Image account',
      accountLabel: 'Studio',
    });
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/connections' && (!init || !init.method)) {
          return Promise.resolve(reply({ connections: [] }));
        }
        if (url === '/api/connections' && init?.method === 'POST') {
          bodies.push(JSON.parse(String(init.body)));
          return Promise.resolve(reply(created, 201));
        }
        return Promise.reject(new Error(`Unexpected request: ${url}`));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderPanel();
    const section = await waitFor(connectionsSection);
    await within(section).findByText('No connections are available.');

    await userEvent.type(
      within(section).getByLabelText('Service kind'),
      'media:image',
    );
    await userEvent.type(within(section).getByLabelText('Label'), 'Image account');
    await userEvent.type(
      within(section).getByLabelText('Account label'),
      'Studio',
    );
    await userEvent.click(
      within(section).getByRole('button', { name: 'Create connection' }),
    );

    await waitFor(() => expect(bodies).toHaveLength(1));
    expect(bodies[0]).toEqual({
      serviceKind: 'media:image',
      label: 'Image account',
      accountLabel: 'Studio',
    });
    expect(
      await within(section).findByRole('heading', { name: 'Image account' }),
    ).toBeInTheDocument();
    expect(
      within(section).getByText('Connection Image account created. Set its credential before use.'),
    ).toBeInTheDocument();
  });

  it('edits metadata, changes status, saves and removes a credential without showing it', async () => {
    const requests: Array<{ url: string; method: string; body: unknown }> = [];
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        if (url === '/api/connections' && method === 'GET') {
          return Promise.resolve(reply({ connections: [connection()] }));
        }
        if (url === '/api/connections/conn-user' && method === 'PATCH') {
          const body = JSON.parse(String(init?.body));
          requests.push({ url, method, body });
          if (body.status === 'disabled') {
            return Promise.resolve(reply(connection({ status: 'disabled' })));
          }
          return Promise.resolve(
            reply(connection({ label: 'Renamed account', accountLabel: null })),
          );
        }
        if (url === '/api/connections/conn-user/credential' && method === 'PUT') {
          const body = JSON.parse(String(init?.body));
          requests.push({ url, method, body });
          return Promise.resolve(
            reply({
              connectionId: 'conn-user',
              apiKeySet: body.apiKey !== null,
              apiKeySource: body.apiKey === null ? 'unset' : 'managed',
              restartRequired: false,
              warning: null,
            }),
          );
        }
        return Promise.reject(new Error(`Unexpected request: ${method} ${url}`));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderPanel();
    const section = await waitFor(connectionsSection);
    const card = (
      await within(section).findByRole('heading', { name: 'Work account' })
    ).closest('article') as HTMLElement;

    const label = within(card).getByLabelText('Label for conn-user');
    await userEvent.clear(label);
    await userEvent.type(label, 'Renamed account');
    const accountLabel = within(card).getByLabelText(
      'Account label for conn-user',
    );
    await userEvent.clear(accountLabel);
    await userEvent.click(
      within(card).getByRole('button', { name: 'Save details for conn-user' }),
    );
    expect(
      await within(section).findByRole('heading', { name: 'Renamed account' }),
    ).toBeInTheDocument();
    expect(requests[0]).toEqual({
      url: '/api/connections/conn-user',
      method: 'PATCH',
      body: { label: 'Renamed account', accountLabel: '' },
    });

    await userEvent.click(
      within(card).getByRole('button', {
        name: 'Disable connection conn-user',
      }),
    );
    expect(
      await within(card).findByRole('button', {
        name: 'Enable connection conn-user',
      }),
    ).toBeInTheDocument();
    expect(requests[1]).toEqual({
      url: '/api/connections/conn-user',
      method: 'PATCH',
      body: { status: 'disabled' },
    });

    const input = within(card).getByLabelText('New API key for conn-user');
    await userEvent.type(input, secret);
    await userEvent.click(
      within(card).getByRole('button', { name: 'Save API key for conn-user' }),
    );
    expect(
      await within(card).findByText('Credential set'),
    ).toBeInTheDocument();
    expect(input).toHaveValue('');
    expect(requests[2]).toEqual({
      url: '/api/connections/conn-user/credential',
      method: 'PUT',
      body: { apiKey: secret },
    });
    expect(document.body.textContent).not.toContain(secret);

    await userEvent.click(
      within(card).getByRole('button', {
        name: 'Remove API key for conn-user',
      }),
    );
    const dialog = await screen.findByRole('dialog', {
      name: 'Remove connection credential',
    });
    await userEvent.click(
      within(dialog).getByRole('button', { name: 'Remove API key' }),
    );
    expect(
      await within(card).findByText('Credential not set'),
    ).toBeInTheDocument();
    expect(requests[3]).toEqual({
      url: '/api/connections/conn-user/credential',
      method: 'PUT',
      body: { apiKey: null },
    });
  });

  it('rotates an existing credential without revealing it', async () => {
    const bodies: unknown[] = [];
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/connections' && (!init || !init.method)) {
          return Promise.resolve(
            reply({ connections: [connection({ secretSet: true })] }),
          );
        }
        if (
          url === '/api/connections/conn-user/credential' &&
          init?.method === 'PUT'
        ) {
          bodies.push(JSON.parse(String(init.body)));
          return Promise.resolve(
            reply({
              connectionId: 'conn-user',
              apiKeySet: true,
              apiKeySource: 'managed',
              restartRequired: false,
              warning: null,
            }),
          );
        }
        return Promise.reject(new Error(`Unexpected request: ${url}`));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderPanel();
    const section = await waitFor(connectionsSection);
    const card = (
      await within(section).findByRole('heading', { name: 'Work account' })
    ).closest('article') as HTMLElement;
    expect(within(card).getByText('Credential set')).toBeInTheDocument();
    const input = within(card).getByLabelText('New API key for conn-user');
    await userEvent.type(input, secret);
    await userEvent.click(
      within(card).getByRole('button', { name: 'Save API key for conn-user' }),
    );

    await waitFor(() => expect(bodies).toHaveLength(1));
    expect(bodies[0]).toEqual({ apiKey: secret });
    expect(input).toHaveValue('');
    expect(within(card).getByText('Credential set')).toBeInTheDocument();
    expect(document.body.textContent).not.toContain(secret);
  });

  it('verifies a user connection and shows the non-secret summary', async () => {
    const verification = {
      passed: true,
      statusCode: 200,
      latencyMs: 12.5,
      checkedAt: '2026-12-14T00:00:00Z',
      detail: 'Health check passed.',
    };
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/connections' && (!init || !init.method)) {
          return Promise.resolve(
            reply({ connections: [connection({ secretSet: true })] }),
          );
        }
        if (
          url === '/api/connections/conn-user/verify' &&
          init?.method === 'POST'
        ) {
          return Promise.resolve(
            reply(
              connection({
                secretSet: true,
                verifiedAt: '2026-12-14T00:00:00Z',
                verification,
              }),
            ),
          );
        }
        return Promise.reject(new Error(`Unexpected request: ${url}`));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderPanel();
    const section = await waitFor(connectionsSection);
    const card = (
      await within(section).findByRole('heading', { name: 'Work account' })
    ).closest('article') as HTMLElement;
    await userEvent.click(
      within(card).getByRole('button', {
        name: 'Verify connection conn-user',
      }),
    );

    expect(await within(card).findByText('Verified')).toBeInTheDocument();
    expect(
      within(card).getByText(/Verification passed: status 200 in 12\.5 ms/),
    ).toBeInTheDocument();
    expect(
      await within(section).findByText('Verification passed for Work account.'),
    ).toBeInTheDocument();
  });

  it('shows a failed verification summary', async () => {
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/connections' && (!init || !init.method)) {
          return Promise.resolve(
            reply({ connections: [connection({ secretSet: true })] }),
          );
        }
        if (
          url === '/api/connections/conn-user/verify' &&
          init?.method === 'POST'
        ) {
          return Promise.resolve(
            reply(
              connection({
                secretSet: true,
                verifiedAt: '2026-12-14T00:00:00Z',
                verification: {
                  passed: false,
                  statusCode: 503,
                  latencyMs: 5,
                  checkedAt: '2026-12-14T00:00:00Z',
                  detail: 'Health check failed.',
                },
              }),
            ),
          );
        }
        return Promise.reject(new Error(`Unexpected request: ${url}`));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderPanel();
    const section = await waitFor(connectionsSection);
    const card = (
      await within(section).findByRole('heading', { name: 'Work account' })
    ).closest('article') as HTMLElement;
    await userEvent.click(
      within(card).getByRole('button', {
        name: 'Verify connection conn-user',
      }),
    );

    expect(
      await within(card).findByText('Verification failed'),
    ).toBeInTheDocument();
    expect(
      within(card).getByText(/Verification failed: status 503 in 5\.0 ms/),
    ).toBeInTheDocument();
    expect(
      await within(section).findByText(
        'Verification failed for Work account. Health check failed.',
      ),
    ).toBeInTheDocument();
  });

  it('shows a verification error with its request id', async () => {
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/connections' && (!init || !init.method)) {
          return Promise.resolve(
            reply({ connections: [connection({ secretSet: true })] }),
          );
        }
        if (
          url === '/api/connections/conn-user/verify' &&
          init?.method === 'POST'
        ) {
          return Promise.resolve(
            reply(
              { error: 'Runtime unavailable.' },
              500,
              { 'X-Request-Id': 'req_verify' },
            ),
          );
        }
        return Promise.reject(new Error(`Unexpected request: ${url}`));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderPanel();
    const section = await waitFor(connectionsSection);
    const card = (
      await within(section).findByRole('heading', { name: 'Work account' })
    ).closest('article') as HTMLElement;
    await userEvent.click(
      within(card).getByRole('button', {
        name: 'Verify connection conn-user',
      }),
    );

    const alert = await within(section).findByRole('alert');
    expect(alert).toHaveTextContent('Connection action failed');
    expect(alert).toHaveTextContent('Runtime unavailable.');
    expect(alert).toHaveTextContent('req_verify');
  });

  it('redacts the entered secret from credential errors', async () => {
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/connections' && (!init || !init.method)) {
          return Promise.resolve(reply({ connections: [connection()] }));
        }
        if (url === '/api/connections/conn-user/credential' && init?.method === 'PUT') {
          return Promise.resolve(
            reply(
              { error: `Provider rejected key ${secret}` },
              500,
              { 'X-Request-Id': 'req_connection_secret' },
            ),
          );
        }
        return Promise.reject(new Error(`Unexpected request: ${url}`));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderPanel();
    const section = await waitFor(connectionsSection);
    const card = (
      await within(section).findByRole('heading', { name: 'Work account' })
    ).closest('article') as HTMLElement;
    const input = within(card).getByLabelText('New API key for conn-user');
    await userEvent.type(input, secret);
    await userEvent.click(
      within(card).getByRole('button', { name: 'Save API key for conn-user' }),
    );

    const alert = await within(section).findByRole('alert');
    expect(alert).toHaveTextContent('Connection action failed');
    expect(alert).toHaveTextContent('[redacted]');
    expect(alert).toHaveTextContent('req_connection_secret');
    expect(alert).not.toHaveTextContent(secret);
    expect(document.body.textContent).not.toContain(secret);
    expect(input).toHaveValue('');
  });

  it('hides admin controls without the admin scope', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/connections') {
        return Promise.resolve(reply({ connections: [connection()] }));
      }
      return Promise.reject(new Error(`Unexpected request: ${url}`));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPanel(['read']);
    const section = await waitFor(connectionsSection);
    await within(section).findByRole('heading', { name: 'Work account' });

    expect(
      within(section).queryByRole('button', { name: 'Create connection' }),
    ).not.toBeInTheDocument();
    expect(
      within(section).queryByLabelText('New API key for conn-user'),
    ).not.toBeInTheDocument();
    expect(
      within(section).getByText(
        'Creating and changing connections needs the admin scope. This session has: read.',
      ),
    ).toBeInTheDocument();
  });
});
