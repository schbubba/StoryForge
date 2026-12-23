import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { reply } from '../test/reply';
import { SettingsPage } from './SettingsPage';

function settingsFetch(
  devices: unknown[] = [],
  options: {
    failInfo?: () => boolean;
    failDevices?: boolean;
    failPairing?: () => boolean;
    failPassword?: boolean;
    me?: unknown;
    readiness?: unknown;
  } = {},
) {
  return vi.fn((input: RequestInfo | URL) => {
    const url = String(input);
    if (url === '/openapi.app.json') {
      return Promise.resolve(reply({ info: { title: 'StoryForge', version: '1.0.0' } }));
    }
    if (url === '/api/info') {
      if (options.failInfo?.()) {
        return Promise.resolve(
          reply({ error: 'Host unavailable.' }, 503, { 'X-Request-Id': 'req_settings' }),
        );
      }
      return Promise.resolve(
        reply({
          product: 'StoryForge',
          version: '1.0.0',
          securityMode: 'network',
          capabilities: ['runs'],
        }),
      );
    }
    if (url === '/api/health/ready') {
      return Promise.resolve(
        reply(
          options.readiness ?? {
            status: 'ready',
            checks: [{ name: 'host', status: 'ok', detail: null }],
          },
        ),
      );
    }
    if (url === '/api/health/ready/summary') {
      return Promise.resolve(reply({ status: 'ready' }));
    }
    if (url === '/api/auth/me') {
      return Promise.resolve(
        reply(
          options.me ?? {
            mode: 'Network',
            actor: 'owner',
            scopes: ['read', 'run', 'admin'],
            kind: 'owner',
          },
        ),
      );
    }
    if (url === '/api/settings') {
      return Promise.resolve(
        reply({
          securityMode: 'network',
          host: '127.0.0.1',
          port: 5180,
          maxJsonBodyBytes: 1048576,
          maxUploadBytes: 26214400,
          restartRequired: false,
          featureFlags: { projects: true, runs: true },
        }),
      );
    }
    if (url === '/api/settings/providers') {
      return Promise.resolve(reply({ providers: [] }));
    }
    if (url === '/api/connections') {
      return Promise.resolve(reply({ connections: [] }));
    }
    if (url === '/api/user/preferences') {
      return Promise.resolve(reply({ version: 1 }));
    }
    if (url === '/api/settings/tls') {
      return Promise.resolve(
        reply({
          mode: 'network',
          hasCertificate: false,
          daysRemaining: 0,
          restartRequired: false,
        }),
      );
    }
    if (url === '/api/settings/backups') {
      return Promise.resolve(reply({ backups: [] }));
    }
    if (url === '/api/settings/full-instance-backups') {
      return Promise.resolve(
        reply({
          status: {
            scheduleEnabled: false,
            intervalHours: 24,
            retentionCount: 7,
            lastAttemptAt: null,
            lastSuccessAt: null,
            lastFailureAt: null,
            lastBackupId: null,
            lastSizeBytes: null,
            lastError: null,
            nextScheduledAt: null,
          },
          backups: [],
        }),
      );
    }
    if (url === '/api/auth/tokens') {
      return Promise.resolve(reply([]));
    }
    if (url === '/api/auth/devices') {
      if (options.failDevices) {
        return Promise.resolve(
          reply({ error: 'Device list failed.' }, 500, { 'X-Request-Id': 'req_devices' }),
        );
      }
      return Promise.resolve(reply(devices));
    }
    if (url === '/api/auth/password') {
      if (options.failPassword) {
        return Promise.resolve(
          reply({ error: 'The current password is wrong.' }, 401, {
            'X-Request-Id': 'req_password',
          }),
        );
      }
      return Promise.resolve(reply(null, 204));
    }
    if (url.startsWith('/api/diagnostics/occurrences')) {
      return Promise.resolve(
        reply({ items: [], total: 0, limit: 50, offset: 0, runtimeUnavailable: false }),
      );
    }
    if (url === '/api/auth/pairing-codes') {
      if (options.failPairing?.()) {
        return Promise.resolve(
          reply({ error: 'Pairing failed.' }, 500, { 'X-Request-Id': 'req_pair' }),
        );
      }
      return Promise.resolve(
        reply({
          code: 'ABCD2345',
          url: 'https://host/pair?code=ABCD2345',
          fingerprint: 'abc123',
          scopes: ['read', 'run', 'approve'],
          expiresAt: '2026-12-13T00:02:00Z',
        }),
      );
    }
    return Promise.reject(new Error(`Unexpected request: ${url}`));
  });
}

function renderSettings() {
  return render(
    <MemoryRouter>
      <SettingsPage />
    </MemoryRouter>,
  );
}

afterEach(() => vi.unstubAllGlobals());

describe('SettingsPage', () => {
  it('shows host information and readiness', async () => {
    vi.stubGlobal('fetch', settingsFetch());

    renderSettings();

    expect(await screen.findByText('StoryForge 1.0.0 · network access')).toBeInTheDocument();
    expect(await screen.findByText('Ready')).toBeInTheDocument();
  });

  it('keeps the full readiness check names from the authenticated route', async () => {
    vi.stubGlobal(
      'fetch',
      settingsFetch([], {
        readiness: {
          status: 'degraded',
          checks: [
            { name: 'host', status: 'ok', detail: null },
            { name: 'runtime', status: 'degraded', detail: 'the runtime is unreachable' },
          ],
        },
      }),
    );

    renderSettings();

    expect(await screen.findByText('Degraded: runtime')).toBeInTheDocument();
  });

  it('pairs a device with read and run access by default', async () => {
    const fetchMock = settingsFetch();
    vi.stubGlobal('fetch', fetchMock);

    renderSettings();
    await screen.findByText('Devices');
    await userEvent.click(screen.getByRole('button', { name: 'Pair a device' }));

    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/auth/pairing-codes',
        expect.objectContaining({
          method: 'POST',
          body: JSON.stringify({ scopes: ['read', 'run'], deviceName: 'tablet' }),
        }),
      ),
    );
    expect(
      await screen.findByRole('img', { name: 'Pairing QR code' }),
    ).toBeInTheDocument();
  });

  it('shows the granted scopes for a paired device', async () => {
    vi.stubGlobal(
      'fetch',
      settingsFetch([
        {
          id: 'dev_1',
          actor: 'tablet',
          scopes: ['read', 'run', 'approve'],
          createdAt: '2026-12-13T00:00:00Z',
          expiresAt: '2027-01-12T00:00:00Z',
          revokedAt: null,
        },
      ]),
    );

    renderSettings();

    expect(await screen.findByText(/read, run, approve/)).toBeInTheDocument();
  });

  it('shows a host failure with its request id and retries', async () => {
    let failInfo = true;
    vi.stubGlobal(
      'fetch',
      settingsFetch([], {
        failInfo: () => failInfo,
        me: { mode: 'Local', actor: 'local', scopes: ['admin'], kind: 'owner' },
      }),
    );

    renderSettings();
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Host unavailable.');
    expect(alert).toHaveTextContent('req_settings');

    failInfo = false;
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('StoryForge 1.0.0 · network access')).toBeInTheDocument();
  });

  it('shows a device-list error with its request id', async () => {
    vi.stubGlobal('fetch', settingsFetch([], { failDevices: true }));

    renderSettings();
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Device list failed.');
    expect(alert).toHaveTextContent('req_devices');
    expect(screen.getByRole('button', { name: 'Try again' })).toBeInTheDocument();
  });

  it('shows a permission notice to non-admin network users', async () => {
    vi.stubGlobal(
      'fetch',
      settingsFetch([], {
        me: { mode: 'Network', actor: 'tablet', scopes: ['read', 'run'], kind: 'device' },
      }),
    );

    renderSettings();
    expect(await screen.findByText('Permission required')).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Devices' })).not.toBeInTheDocument();
  });

  it('uses the latest scopes when retrying a failed pairing request', async () => {
    let fail = true;
    const fetchMock = settingsFetch([], {
      failPairing: () => {
        if (fail) {
          fail = false;
          return true;
        }
        return false;
      },
    });
    vi.stubGlobal('fetch', fetchMock);

    renderSettings();
    await screen.findByText('Devices');
    await userEvent.click(screen.getByRole('button', { name: 'Pair a device' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Pairing failed.');
    expect(alert).toHaveTextContent('req_pair');

    await userEvent.click(screen.getByLabelText('Approve runs'));
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));

    await waitFor(() =>
      expect(
        fetchMock.mock.calls.filter(([url]) => String(url) === '/api/auth/pairing-codes'),
      ).toHaveLength(2),
    );
    expect(fetchMock).toHaveBeenLastCalledWith(
      '/api/auth/pairing-codes',
      expect.objectContaining({
        body: JSON.stringify({
          scopes: ['read', 'run', 'approve'],
          deviceName: 'tablet',
        }),
      }),
    );
  });

  it('adds approve access when the owner chooses it', async () => {
    const fetchMock = settingsFetch();
    vi.stubGlobal('fetch', fetchMock);

    renderSettings();
    await screen.findByText('Devices');
    await userEvent.click(screen.getByLabelText('Approve runs'));
    await userEvent.click(screen.getByRole('button', { name: 'Pair a device' }));

    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/auth/pairing-codes',
        expect.objectContaining({
          method: 'POST',
          body: JSON.stringify({
            scopes: ['read', 'run', 'approve'],
            deviceName: 'tablet',
          }),
        }),
      ),
    );
  });

  it('changes the owner password and clears the fields', async () => {
    const fetchMock = settingsFetch();
    vi.stubGlobal('fetch', fetchMock);

    renderSettings();
    await userEvent.type(
      await screen.findByLabelText('Current password'),
      'current-secret',
    );
    await userEvent.type(
      screen.getByLabelText('New password (12 or more characters)'),
      'new-secret-1234',
    );
    await userEvent.type(
      screen.getByLabelText('Confirm new password'),
      'new-secret-1234',
    );
    await userEvent.click(screen.getByRole('button', { name: 'Change password' }));

    expect(await screen.findByText(/Password changed\./)).toBeInTheDocument();
    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/auth/password',
        expect.objectContaining({
          method: 'POST',
          body: JSON.stringify({
            currentPassword: 'current-secret',
            newPassword: 'new-secret-1234',
          }),
        }),
      ),
    );
    expect(screen.getByLabelText('Current password')).toHaveValue('');
    expect(screen.getByLabelText('New password (12 or more characters)')).toHaveValue('');
    expect(screen.getByLabelText('Confirm new password')).toHaveValue('');
  });

  it('shows a wrong current password and keeps the entered values', async () => {
    vi.stubGlobal('fetch', settingsFetch([], { failPassword: true }));

    renderSettings();
    await userEvent.type(
      await screen.findByLabelText('Current password'),
      'wrong-secret',
    );
    await userEvent.type(
      screen.getByLabelText('New password (12 or more characters)'),
      'new-secret-1234',
    );
    await userEvent.type(
      screen.getByLabelText('Confirm new password'),
      'new-secret-1234',
    );
    await userEvent.click(screen.getByRole('button', { name: 'Change password' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent(
      'The current password is wrong. Enter the password you use now.',
    );
    expect(alert).toHaveTextContent('req_password');
    expect(screen.getByLabelText('Current password')).toHaveValue('wrong-secret');
  });

  it('checks password confirmation before sending', async () => {
    const fetchMock = settingsFetch();
    vi.stubGlobal('fetch', fetchMock);

    renderSettings();
    await userEvent.type(
      await screen.findByLabelText('Current password'),
      'current-secret',
    );
    await userEvent.type(
      screen.getByLabelText('New password (12 or more characters)'),
      'new-secret-1234',
    );
    await userEvent.type(screen.getByLabelText('Confirm new password'), 'different-secret');
    await userEvent.click(screen.getByRole('button', { name: 'Change password' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'The new password and confirmation do not match.',
    );
    expect(fetchMock).not.toHaveBeenCalledWith('/api/auth/password', expect.anything());
  });

  it('lets a human Viewer use self-service controls but not installation controls', async () => {
    const fetchMock = settingsFetch([], {
      me: {
        mode: 'Network',
        actor: 'viewer',
        kind: 'user',
        principalType: 'human',
        scopes: ['read', 'run', 'approve', 'admin', 'audit-read', 'audit-export', 'audit-admin'],
        permissions: [
          'organization.read',
          'project.read',
          'project.connections.read',
          'workflow.read',
          'artifact.read',
          'connection.read',
        ],
      },
    });
    vi.stubGlobal('fetch', fetchMock);

    renderSettings();

    expect(
      await screen.findByRole('button', { name: 'Save preferences' }),
    ).toBeInTheDocument();
    expect(
      screen.getByRole('heading', { name: 'Change password' }),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        'Changing host settings needs the installation.manage permission.',
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        'Provider management needs the installation.manage permission.',
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        'Certificate management needs the installation.manage permission.',
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        'Creating a backup needs the installation.manage permission.',
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        'Creating and changing connections needs the connection.manage permission.',
      ),
    ).toBeInTheDocument();
    const paths = fetchMock.mock.calls.map(([input]) => String(input));
    for (const path of [
      '/api/settings',
      '/api/settings/providers',
      '/api/settings/tls',
      '/api/settings/backups',
      '/api/health/ready',
    ]) {
      expect(paths).not.toContain(path);
    }
    expect(paths).toContain('/api/health/ready/summary');
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(
      screen.queryByRole('heading', { name: 'API tokens' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('heading', { name: 'Devices' }),
    ).not.toBeInTheDocument();
  });

  it('keeps installation data readable for a read-only owner credential', async () => {
    const fetchMock = settingsFetch([], {
      me: {
        mode: 'Network',
        actor: 'read-only-tablet',
        kind: 'device',
        principalType: 'human',
        scopes: ['read'],
        permissions: [
          'installation.read',
          'installation.manage',
          'auth.manage',
          'connection.read',
          'connection.manage',
        ],
      },
    });
    vi.stubGlobal('fetch', fetchMock);

    renderSettings();

    expect(await screen.findByText('127.0.0.1:5180')).toBeInTheDocument();
    expect(
      screen.getByText(
        'Changing host settings needs the admin scope. This session has: read.',
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        'Provider management needs the admin scope. This session has: read.',
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        'Certificate management needs the admin scope. This session has: read.',
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        'Creating a backup needs the admin scope. This session has: read.',
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        'Changing preferences needs the admin scope. This session has: read.',
      ),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Save host settings' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Save preferences' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('heading', { name: 'Change password' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('heading', { name: 'API tokens' }),
    ).not.toBeInTheDocument();
    const paths = fetchMock.mock.calls.map(([input]) => String(input));
    for (const path of [
      '/api/settings',
      '/api/settings/providers',
      '/api/settings/tls',
      '/api/settings/backups',
      '/api/health/ready',
    ]) {
      expect(paths).toContain(path);
    }
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('hides installation controls from an organization administrator', async () => {
    vi.stubGlobal(
      'fetch',
      settingsFetch([], {
        me: {
          mode: 'Network',
          actor: 'org-admin',
          kind: 'user',
          principalType: 'human',
          scopes: ['read', 'run', 'approve', 'admin', 'audit-read', 'audit-export', 'audit-admin'],
          permissions: [
            'organization.read',
            'organization.members.manage',
            'project.read',
            'project.update',
            'project.archive',
            'project.export',
            'connection.read',
            'connection.manage',
            'project.connections.manage',
          ],
        },
      }),
    );

    renderSettings();

    expect(
      await screen.findByRole('button', { name: 'Create connection' }),
    ).toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: 'Save preferences' }),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        'Changing host settings needs the installation.manage permission.',
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        'Managing API tokens and devices needs the auth.manage permission.',
      ),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('heading', { name: 'API tokens' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('heading', { name: 'Devices' }),
    ).not.toBeInTheDocument();
  });

  it('provides section links for settings sections and focuses the target heading', async () => {
    vi.stubGlobal('fetch', settingsFetch());
    vi.stubGlobal(
      'matchMedia',
      vi.fn(() => ({ matches: true })),
    );
    const scrollIntoView = vi.fn();
    const original = Element.prototype.scrollIntoView;
    Element.prototype.scrollIntoView = scrollIntoView;
    try {
      renderSettings();

      const nav = await screen.findByRole('navigation', {
        name: 'Settings sections',
      });
      await waitFor(
        () =>
          expect(screen.getAllByRole('link', { name: 'Application API' })).toHaveLength(1),
        { timeout: 2000 },
      );
      const sections = [
        ['Host', 'settings-host'],
        ['Host settings', 'host-settings-heading'],
        ['Providers', 'providers-heading'],
        ['Connections', 'connections-heading'],
        ['Preferences', 'preferences-heading'],
        ['TLS and certificates', 'host-tls-heading'],
        ['Partial host backups', 'host-backups-heading'],
        ['Full-instance backups', 'full-instance-backups-heading'],
        ['Diagnostics', 'host-diagnostics-heading'],
        ['Errors and warnings', 'diagnostics-occurrences-heading'],
        ['Change password', 'settings-password'],
        ['API tokens', 'api-tokens-heading'],
        ['Device access', 'settings-devices'],
        ['Application API', 'settings-api'],
        ['Data', 'settings-data'],
      ] as const;
      expect(within(nav).getAllByRole('link')).toHaveLength(sections.length);
      for (const [label, id] of sections) {
        expect(within(nav).getByRole('link', { name: label })).toHaveAttribute(
          'href',
          `#${id}`,
        );
        expect(document.getElementById(id)).toHaveAttribute('tabindex', '-1');
      }

      await userEvent.click(
        within(nav).getByRole('link', { name: 'Data' }),
      );
      expect(screen.getByRole('heading', { name: 'Data' })).toHaveFocus();
      expect(scrollIntoView).toHaveBeenCalledWith({
        block: 'start',
        behavior: 'auto',
      });
    } finally {
      if (original) {
        Element.prototype.scrollIntoView = original;
      } else {
        Reflect.deleteProperty(Element.prototype, 'scrollIntoView');
      }
    }
  });
});
