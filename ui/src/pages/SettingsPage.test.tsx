import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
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

afterEach(() => vi.unstubAllGlobals());

describe('SettingsPage', () => {
  it('shows host information and readiness', async () => {
    vi.stubGlobal('fetch', settingsFetch());

    render(<SettingsPage />);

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

    render(<SettingsPage />);

    expect(await screen.findByText('Degraded: runtime')).toBeInTheDocument();
  });

  it('pairs a device with read and run access by default', async () => {
    const fetchMock = settingsFetch();
    vi.stubGlobal('fetch', fetchMock);

    render(<SettingsPage />);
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

    render(<SettingsPage />);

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

    render(<SettingsPage />);
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Host unavailable.');
    expect(alert).toHaveTextContent('req_settings');

    failInfo = false;
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('StoryForge 1.0.0 · network access')).toBeInTheDocument();
  });

  it('shows a device-list error with its request id', async () => {
    vi.stubGlobal('fetch', settingsFetch([], { failDevices: true }));

    render(<SettingsPage />);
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

    render(<SettingsPage />);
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

    render(<SettingsPage />);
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

    render(<SettingsPage />);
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

    render(<SettingsPage />);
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

    render(<SettingsPage />);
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

    render(<SettingsPage />);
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
});
