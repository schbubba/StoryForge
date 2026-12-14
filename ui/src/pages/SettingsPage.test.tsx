import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { reply } from '../test/reply';
import { SettingsPage } from './SettingsPage';

function settingsFetch(devices: unknown[] = []) {
  return vi.fn((input: RequestInfo | URL) => {
    const url = String(input);
    if (url === '/openapi.app.json') {
      return Promise.resolve(reply({ info: { title: 'StoryForge', version: '1.0.0' } }));
    }
    if (url === '/api/health/ready') {
      return Promise.resolve(
        reply({
          status: 'ready',
          checks: [{ name: 'host', status: 'ok', detail: null }],
        }),
      );
    }
    if (url === '/api/auth/me') {
      return Promise.resolve(
        reply({
          mode: 'Network',
          actor: 'owner',
          scopes: ['read', 'run', 'admin'],
          kind: 'owner',
        }),
      );
    }
    if (url === '/api/auth/devices') {
      return Promise.resolve(reply(devices));
    }
    if (url === '/api/auth/pairing-codes') {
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
});
