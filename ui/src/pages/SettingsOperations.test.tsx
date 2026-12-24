import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { reply } from '../test/reply';
import { SettingsPage } from './SettingsPage';

type Handler = (init?: RequestInit) => Response | Promise<Response>;

function textReply(
  body: string,
  status = 200,
  headers: Record<string, string> = {},
): Response {
  const values = new Map(
    Object.entries(headers).map(([name, value]) => [name.toLowerCase(), value]),
  );
  return {
    ok: status >= 200 && status < 300,
    status,
    headers: {
      get: (name: string) => values.get(name.toLowerCase()) ?? null,
    },
    text: async () => body,
    json: async () => JSON.parse(body) as unknown,
  } as Response;
}

const settingsFixture = {
  securityMode: 'network',
  host: '127.0.0.1',
  port: 5180,
  maxJsonBodyBytes: 1048576,
  maxUploadBytes: 26214400,
  restartRequired: false,
  featureFlags: { projects: true, runs: true, artifacts: true, settings: true },
  apiKey: 'fixture-provider-key-not-real',
  dataDirectory: 'C:\\fixture-private-folder\\data',
};

const tlsFixture = {
  mode: 'network',
  hasCertificate: false,
  daysRemaining: 0,
  restartRequired: false,
};

function hostFetch(overrides: Record<string, Handler> = {}) {
  const defaults: Record<string, Handler> = {
    'GET /openapi.app.json': () =>
      reply({ info: { title: 'StoryForge', version: '1.0.0' } }),
    'GET /api/info': () =>
      reply({
        product: 'StoryForge',
        version: '1.0.0',
        securityMode: 'network',
        capabilities: ['runs'],
      }),
    'GET /api/health/ready': () =>
      reply({
        status: 'ready',
        checks: [{ name: 'host', status: 'ok', detail: null }],
      }),
    'GET /api/health/ready/summary': () => reply({ status: 'ready' }),
    'GET /api/auth/me': () =>
      reply({
        mode: 'Network',
        actor: 'owner',
        scopes: ['read', 'run', 'approve', 'admin'],
        kind: 'owner',
      }),
    'GET /api/settings': () => reply(settingsFixture),
    'GET /api/settings/providers': () => reply({ providers: [] }),
    'GET /api/connections': () => reply({ connections: [] }),
    'GET /api/user/preferences': () => reply({ version: 1 }),
    'GET /api/settings/tls': () => reply(tlsFixture),
    'GET /api/settings/backups': () => reply({ backups: [] }),
    'GET /api/settings/full-instance-backups': () =>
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
    'GET /api/auth/tokens': () => reply([]),
    'GET /api/auth/devices': () => reply([]),
  };
  const handlers = { ...defaults, ...overrides };
  const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    const method = (init?.method ?? 'GET').toUpperCase();
    let handler = handlers[`${method} ${url}`];
    if (
      !handler &&
      method === 'GET' &&
      url.startsWith('/api/diagnostics/occurrences')
    ) {
      handler = () =>
        reply({ items: [], total: 0, limit: 50, offset: 0, runtimeUnavailable: false });
    }
    if (!handler) {
      return Promise.reject(new Error(`Unexpected request: ${method} ${url}`));
    }
    return Promise.resolve(handler(init));
  });
  vi.stubGlobal('fetch', fetchMock);
  return fetchMock;
}

function renderSettings() {
  return render(
    <MemoryRouter>
      <SettingsPage />
    </MemoryRouter>,
  );
}

function sectionByHeading(name: string) {
  const heading = screen.getByRole('heading', { name });
  const section = heading.closest('section');
  if (!section) {
    throw new Error(`No section around heading ${name}.`);
  }
  return section as HTMLElement;
}

function captureDownloads() {
  const createObjectURL = vi.fn(() => 'blob:fixture-download');
  const revokeObjectURL = vi.fn();
  Object.defineProperty(URL, 'createObjectURL', {
    configurable: true,
    value: createObjectURL,
  });
  Object.defineProperty(URL, 'revokeObjectURL', {
    configurable: true,
    value: revokeObjectURL,
  });
  const click = vi
    .spyOn(HTMLAnchorElement.prototype, 'click')
    .mockImplementation(() => undefined);
  return { createObjectURL, revokeObjectURL, click };
}

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('Settings host operations', () => {
  it('inspects and saves safe host settings and shows the restart requirement', async () => {
    const updated = {
      ...settingsFixture,
      host: '127.0.0.2',
      port: 5190,
      restartRequired: true,
    };
    const fetchMock = hostFetch({
      'PATCH /api/settings': () => reply(updated),
    });

    renderSettings();
    const section = await waitFor(() => sectionByHeading('Host settings'));
    expect(
      await within(section).findByText('127.0.0.1:5180'),
    ).toBeInTheDocument();
    expect(
      within(section).queryByText(/fixture-provider-key-not-real/),
    ).not.toBeInTheDocument();
    expect(
      within(section).queryByText(/fixture-private-folder/),
    ).not.toBeInTheDocument();
    expect(
      within(section).getByText(/Changes to security mode, bind address, or port/),
    ).toBeInTheDocument();
    await waitFor(() =>
      expect(within(section).getByLabelText('Bind address')).toHaveValue(
        '127.0.0.1',
      ),
    );
    expect(within(section).getByLabelText('Port')).toHaveValue(5180);

    await userEvent.clear(within(section).getByLabelText('Bind address'));
    await userEvent.type(
      within(section).getByLabelText('Bind address'),
      '127.0.0.2',
    );
    await userEvent.clear(within(section).getByLabelText('Port'));
    await userEvent.type(within(section).getByLabelText('Port'), '5190');
    await userEvent.click(
      within(section).getByRole('button', { name: 'Save host settings' }),
    );

    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/settings',
        expect.objectContaining({
          method: 'PATCH',
          body: JSON.stringify({
            securityMode: 'network',
            host: '127.0.0.2',
            port: 5190,
          }),
        }),
      ),
    );
    expect(
      await within(section).findByText(
        'Restart required. Saved host changes are not active until the host restarts.',
      ),
    ).toBeInTheDocument();
    expect(
      within(section).getByText(
        'Host settings saved. Restart the host to apply these changes.',
      ),
    ).toBeInTheDocument();
    expect(within(section).getByText('127.0.0.2:5190')).toBeInTheDocument();

    await userEvent.clear(within(section).getByLabelText('Bind address'));
    await userEvent.click(
      within(section).getByRole('button', { name: 'Save host settings' }),
    );
    expect(await within(section).findByRole('alert')).toHaveTextContent(
      'Enter a host IP address.',
    );
    expect(
      within(section).queryByText(
        'Host settings saved. Restart the host to apply these changes.',
      ),
    ).not.toBeInTheDocument();
  });

  it('validates host settings before sending them', async () => {
    const fetchMock = hostFetch();
    renderSettings();
    const section = await waitFor(() => sectionByHeading('Host settings'));
    await within(section).findByText('127.0.0.1:5180');
    await waitFor(() =>
      expect(within(section).getByLabelText('Bind address')).toHaveValue(
        '127.0.0.1',
      ),
    );
    await userEvent.clear(within(section).getByLabelText('Bind address'));
    await userEvent.click(
      within(section).getByRole('button', { name: 'Save host settings' }),
    );

    const alert = await within(section).findByRole('alert');
    expect(alert).toHaveTextContent('Enter a host IP address.');
    expect(
      fetchMock.mock.calls.filter(
        ([url, init]) =>
          String(url) === '/api/settings' &&
          (init as RequestInit | undefined)?.method === 'PATCH',
      ),
    ).toHaveLength(0);
  });

  it('loads providers, saves an endpoint, verifies it, toggles enablement, and manages models', async () => {
    const provider = {
      providerId: 'local-a',
      enabled: false,
      verified: false,
      modelCount: 1,
      apiKeySet: true,
      apiKeySource: 'managed',
      restartRequired: false,
      warning: null,
      apiKey: 'fixture-provider-key-not-real',
    };
    const verification = {
      providerId: 'local-a',
      baseUrl: 'https://user:fixture-pass@provider.test:8443/v1?key=fixture-secret',
      healthMethod: 'GET',
      healthPath: '/health',
      statusCode: 200,
      latencyMs: 12.34,
      verifiedAt: '2026-12-15T00:00:00Z',
    };
    const notLoaded = {
      providerId: 'local-a',
      modelId: 'm1',
      state: 'not_loaded',
      capabilities: ['text'],
      modelPath: 'C:\\fixture-private-folder\\model.bin',
    };
    const loaded = { ...notLoaded, state: 'loaded' };
    const unloaded = { ...notLoaded, state: 'not_loaded' };
    let providerState = { ...provider };
    const fetchMock = hostFetch({
      'GET /api/settings/providers': () => reply({ providers: [provider] }),
      'PATCH /api/settings/providers/local-a': (init) => {
        const body = JSON.parse(String(init?.body)) as {
          enabled?: boolean;
          baseUrl?: string;
        };
        providerState = {
          ...providerState,
          ...(body.enabled !== undefined ? { enabled: body.enabled } : {}),
          ...(body.baseUrl ? { verified: false } : {}),
        };
        return reply(providerState);
      },
      'POST /api/settings/providers/local-a/verify': () => reply(verification),
      'GET /api/settings/providers/local-a/models': () =>
        reply({ providerId: 'local-a', models: [notLoaded] }),
      'POST /api/settings/providers/local-a/models/m1/load': () =>
        reply(loaded),
      'POST /api/settings/providers/local-a/models/m1/unload': () =>
        reply(unloaded),
    });

    renderSettings();
    const section = await waitFor(() => sectionByHeading('Providers'));
    expect(await within(section).findByText('local-a')).toBeInTheDocument();
    expect(within(section).getByText('Disabled')).toBeInTheDocument();
    expect(
      within(section).queryByText(/fixture-provider-key-not-real/),
    ).not.toBeInTheDocument();

    await userEvent.click(
      within(section).getByRole('button', { name: 'Enable local-a' }),
    );
    expect(
      await within(section).findByText('Provider local-a enabled.'),
    ).toBeInTheDocument();
    expect(within(section).getByText('Enabled')).toBeInTheDocument();

    await userEvent.type(
      within(section).getByLabelText('Endpoint URL for local-a (optional)'),
      'https://override.test/v1',
    );
    await userEvent.click(
      within(section).getByRole('button', { name: 'Save endpoint for local-a' }),
    );
    expect(
      await within(section).findByText('Endpoint saved for local-a.'),
    ).toBeInTheDocument();
    expect(
      within(section).getByLabelText('Endpoint URL for local-a (optional)'),
    ).toHaveValue('');

    await userEvent.click(
      within(section).getByRole('button', { name: 'Verify local-a' }),
    );
    expect(
      await within(section).findByText('Provider local-a verified.'),
    ).toBeInTheDocument();
    expect(
      within(section).getByText('https://provider.test:8443/v1', {
        exact: false,
      }),
    ).toBeInTheDocument();
    expect(
      within(section).queryByText(/fixture-pass|fixture-secret|user:/),
    ).not.toBeInTheDocument();
    expect(within(section).getByText('Verified')).toBeInTheDocument();

    await userEvent.click(
      within(section).getByRole('button', {
        name: 'Inspect models for local-a',
      }),
    );
    expect(await within(section).findByText('m1')).toBeInTheDocument();
    expect(
      within(section).getByRole('button', { name: 'Reload models for local-a' }),
    ).toBeInTheDocument();
    expect(within(section).getByText('Not loaded')).toBeInTheDocument();
    expect(
      within(section).queryByText(/fixture-private-folder/),
    ).not.toBeInTheDocument();

    await userEvent.click(
      within(section).getByRole('button', { name: 'Load m1' }),
    );
    expect(
      await within(section).findByText('Model m1 is loaded.'),
    ).toBeInTheDocument();
    expect(within(section).getByText('Loaded')).toBeInTheDocument();

    await userEvent.click(
      within(section).getByRole('button', { name: 'Unload m1' }),
    );
    expect(
      await within(section).findByText('Model m1 is not loaded.'),
    ).toBeInTheDocument();
    expect(within(section).getByText('Not loaded')).toBeInTheDocument();

    const providerPatches = fetchMock.mock.calls.filter(
      ([url, init]) =>
        String(url) === '/api/settings/providers/local-a' &&
        (init as RequestInit | undefined)?.method === 'PATCH',
    );
    expect(providerPatches).toHaveLength(2);
    expect(providerPatches[0][1]).toEqual(
      expect.objectContaining({
        body: JSON.stringify({ enabled: true }),
      }),
    );
    expect(providerPatches[1][1]).toEqual(
      expect.objectContaining({
        body: JSON.stringify({ baseUrl: 'https://override.test/v1' }),
      }),
    );

    await userEvent.type(
      within(section).getByLabelText('Endpoint URL for local-a (optional)'),
      'https://new.test/v1',
    );
    await userEvent.click(
      within(section).getByRole('button', { name: 'Save endpoint for local-a' }),
    );
    expect(
      await within(section).findByText('Endpoint saved for local-a.'),
    ).toBeInTheDocument();
    expect(
      within(section).queryByText(/Verified local-a at/),
    ).not.toBeInTheDocument();
    expect(within(section).queryByText('m1')).not.toBeInTheDocument();
    expect(
      fetchMock.mock.calls.filter(
        ([url, init]) =>
          String(url) === '/api/settings/providers/local-a' &&
          (init as RequestInit | undefined)?.method === 'PATCH',
      ),
    ).toHaveLength(3);
  });

  it('keeps model controls unavailable while a provider is disabled', async () => {
    hostFetch({
      'GET /api/settings/providers': () =>
        reply({
          providers: [
            {
              providerId: 'disabled-a',
              enabled: false,
              verified: false,
              modelCount: 2,
              apiKeySet: false,
              apiKeySource: 'unset',
              restartRequired: false,
              warning: null,
            },
          ],
        }),
    });

    renderSettings();
    const section = await waitFor(() => sectionByHeading('Providers'));
    expect(await within(section).findByText('disabled-a')).toBeInTheDocument();
    expect(
      within(section).getByText(
        'Enable this provider before inspecting or managing its models.',
      ),
    ).toBeInTheDocument();
    expect(
      within(section).getByRole('button', {
        name: 'Inspect models for disabled-a',
      }),
    ).toBeDisabled();
  });

  it('shows a provider action error with its request id and retries a failed provider list', async () => {
    let failList = true;
    hostFetch({
      'GET /api/settings/providers': () => {
        if (failList) {
          return reply({ error: 'Provider list failed.' }, 500, {
            'X-Request-Id': 'req_providers',
          });
        }
        return reply({
          providers: [
            {
              providerId: 'local-a',
              enabled: true,
              verified: false,
              modelCount: 0,
              apiKeySet: false,
              apiKeySource: 'unset',
              restartRequired: false,
              warning: null,
            },
          ],
        });
      },
      'POST /api/settings/providers/local-a/verify': () =>
        reply({ error: 'Verify endpoint timed out.' }, 504, {
          'X-Request-Id': 'req_verify',
        }),
    });

    renderSettings();
    const section = await waitFor(() => sectionByHeading('Providers'));
    const alert = await within(section).findByRole('alert');
    expect(alert).toHaveTextContent('Provider list failed.');
    expect(alert).toHaveTextContent('req_providers');

    failList = false;
    await userEvent.click(within(section).getByRole('button', { name: 'Try again' }));
    expect(await within(section).findByText('local-a')).toBeInTheDocument();

    await userEvent.click(
      within(section).getByRole('button', { name: 'Verify local-a' }),
    );
    const actionAlert = await within(section).findByRole('alert');
    expect(actionAlert).toHaveTextContent('Provider action failed');
    expect(actionAlert).toHaveTextContent('Verify endpoint timed out.');
    expect(actionAlert).toHaveTextContent('req_verify');
  });

  it('shows TLS status, generates and imports certificates, and downloads the CA', async () => {
    let importBody: unknown = null;
    let failImport = true;
    const generatedTls = {
      ...tlsFixture,
      hasCertificate: true,
      subject: 'CN=host',
      issuer: 'CN=StoryForge Local CA',
      notBefore: '2026-01-01T00:00:00Z',
      notAfter: '2027-01-01T00:00:00Z',
      fingerprint: 'FP-FIXTURE-123',
      daysRemaining: 300,
      restartRequired: true,
      privateKeyPem: 'fixture-private-key-value',
      certificatePath: 'C:\\fixture-private-folder\\host.pfx',
    };
    const fetchMock = hostFetch({
      'POST /api/settings/tls/generate': () => reply(generatedTls),
      'POST /api/settings/tls/import': (init) => {
        importBody = JSON.parse(String(init?.body)) as unknown;
        if (failImport) {
          return reply(
            { error: 'The certificate and private key do not match.' },
            400,
            { 'X-Request-Id': 'req_import' },
          );
        }
        return reply(generatedTls);
      },
      'GET /api/settings/tls/ca': () =>
        textReply('-----BEGIN CERTIFICATE-----\nfixture-ca\n-----END CERTIFICATE-----\n'),
    });
    const download = captureDownloads();

    renderSettings();
    const section = await waitFor(() => sectionByHeading('TLS and certificates'));
    expect(await within(section).findByText('None')).toBeInTheDocument();
    expect(
      within(section).getByText(
        'Certificate changes need a host restart to take effect. No key material is shown here.',
      ),
    ).toBeInTheDocument();

    await userEvent.click(
      within(section).getByRole('button', { name: 'Generate certificate' }),
    );
    expect(
      await within(section).findByText(
        'Restart required to use the stored certificate.',
      ),
    ).toBeInTheDocument();
    expect(within(section).getByText('CN=host')).toBeInTheDocument();
    expect(within(section).getByText('FP-FIXTURE-123')).toBeInTheDocument();
    expect(
      within(section).queryByText(/fixture-private-key-value|fixture-private-folder/),
    ).not.toBeInTheDocument();

    const certInput = within(section).getByLabelText('Certificate PEM');
    const keyInput = within(section).getByLabelText('Private key PEM');
    await userEvent.type(certInput, 'fixture-certificate-pem');
    await userEvent.type(keyInput, 'fixture-import-private-key');
    await userEvent.click(
      within(section).getByRole('button', { name: 'Import certificate' }),
    );

    const alert = await within(section).findByRole('alert');
    expect(alert).toHaveTextContent('Certificate action failed');
    expect(alert).toHaveTextContent(
      'The certificate and private key do not match.',
    );
    expect(alert).toHaveTextContent('req_import');
    expect(keyInput).toHaveValue('');
    expect(certInput).toHaveValue('fixture-certificate-pem');
    expect(importBody).toEqual({
      certificatePem: 'fixture-certificate-pem',
      privateKeyPem: 'fixture-import-private-key',
    });

    failImport = false;
    await userEvent.type(keyInput, 'fixture-import-private-key-2');
    await userEvent.click(
      within(section).getByRole('button', { name: 'Import certificate' }),
    );
    expect(
      await within(section).findByText(
        'Certificate imported. Restart the host to use the new certificate.',
      ),
    ).toBeInTheDocument();
    expect(certInput).toHaveValue('');
    expect(keyInput).toHaveValue('');

    await userEvent.click(
      within(section).getByRole('button', { name: 'Download CA certificate' }),
    );
    expect(
      await within(section).findByText('CA certificate downloaded.'),
    ).toBeInTheDocument();
    expect(download.click).toHaveBeenCalled();
    expect(download.createObjectURL).toHaveBeenCalled();
    expect(download.revokeObjectURL).toHaveBeenCalledWith('blob:fixture-download');
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/settings/tls/ca',
      expect.objectContaining({
        headers: { Accept: 'application/json, text/plain' },
      }),
    );
  });

  it('shows the CA download error with its request id', async () => {
    hostFetch({
      'GET /api/settings/tls/ca': () =>
        reply({ error: 'The host has no local CA certificate.' }, 404, {
          'X-Request-Id': 'req_ca',
        }),
    });
    renderSettings();
    const section = await waitFor(() => sectionByHeading('TLS and certificates'));
    await within(section).findByText('None');
    await userEvent.click(
      within(section).getByRole('button', { name: 'Download CA certificate' }),
    );
    const alert = await within(section).findByRole('alert');
    expect(alert).toHaveTextContent('Certificate action failed');
    expect(alert).toHaveTextContent('The host has no local CA certificate.');
    expect(alert).toHaveTextContent('req_ca');
  });

  it('lists and creates host backups without showing internal paths', async () => {
    const fetchMock = hostFetch({
      'GET /api/settings/backups': () =>
        reply({
          backups: [
            {
              backupId: 'backup-1',
              createdAt: '2026-12-14T00:00:00Z',
              sizeBytes: 2048,
              path: 'C:\\fixture-private-folder\\backup-1.zip',
            },
          ],
        }),
      'POST /api/settings/backups': () =>
        reply(
          {
            backupId: 'backup-2',
            createdAt: '2026-12-15T00:00:00Z',
            sizeBytes: 4096,
          },
          201,
        ),
    });

    renderSettings();
    const section = await waitFor(() => sectionByHeading('Partial host backups'));
    expect(await within(section).findByText('backup-1')).toBeInTheDocument();
    expect(within(section).getByText(/2\.0 KiB/)).toBeInTheDocument();
    expect(
      within(section).queryByText(/fixture-private-folder/),
    ).not.toBeInTheDocument();

    await userEvent.click(
      within(section).getByRole('button', { name: 'Create backup' }),
    );
    expect(
      await within(section).findByText('Backup created.'),
    ).toBeInTheDocument();
    expect(within(section).getByText('backup-2')).toBeInTheDocument();
    expect(
      fetchMock.mock.calls.filter(
        ([url, init]) =>
          String(url) === '/api/settings/backups' &&
          (init as RequestInit | undefined)?.method === 'POST',
      ),
    ).toHaveLength(1);
  });

  it('shows full-instance backup status, help and archives separately from partial host backups', async () => {
    const fetchMock = hostFetch({
      'GET /api/settings/full-instance-backups': () =>
        reply({
          status: {
            scheduleEnabled: true,
            intervalHours: 12,
            retentionCount: 4,
            lastAttemptAt: '2026-12-23T10:00:00Z',
            lastSuccessAt: '2026-12-23T10:00:05Z',
            lastFailureAt: '2026-12-22T22:00:03Z',
            lastBackupId: 'full-20261223-100000',
            lastSizeBytes: 2048,
            lastError: 'The previous attempt could not read the passphrase file.',
            nextScheduledAt: '2026-12-23T22:00:00Z',
          },
          backups: [
            {
              backupId: 'full-20261223-100000',
              createdAt: '2026-12-23T10:00:00Z',
              sizeBytes: 2048,
              encrypted: true,
              path: 'C:\\\\fixture-private-folder\\\\full.sfbackup',
            },
          ],
        }),
    });

    renderSettings();
    const section = await waitFor(() =>
      sectionByHeading('Full-instance backups'),
    );
    expect(
      (await within(section).findAllByText('full-20261223-100000')).length,
    ).toBeGreaterThan(0);
    expect(within(section).getByText('Enabled')).toBeInTheDocument();
    expect(within(section).getByText('12 hours')).toBeInTheDocument();
    expect(within(section).getByText('4 archives')).toBeInTheDocument();
    expect(
      within(section).getByText(
        'The previous attempt could not read the passphrase file.',
      ),
    ).toBeInTheDocument();
    expect(
      within(section).getByText(/Restore is CLI-only on an empty data directory/),
    ).toBeInTheDocument();
    expect(
      within(section).getByText(/It is not a full-instance backup/),
    ).toBeInTheDocument();
    expect(within(section).getAllByText(/2\.0 KiB/).length).toBeGreaterThan(0);
    expect(within(section).getByText(/Encrypted/)).toBeInTheDocument();
    expect(
      within(section).queryByText(/fixture-private-folder/),
    ).not.toBeInTheDocument();
    expect(
      fetchMock.mock.calls.some(
        ([url]) => String(url) === '/api/settings/full-instance-backups',
      ),
    ).toBe(true);
  });

  it('creates and downloads a diagnostics bundle with its request id on failure', async () => {
    let failDownload = false;
    const bundle = {
      bundleId: 'diag-20261215',
      createdAt: '2026-12-15T00:00:00Z',
      sizeBytes: 1024,
      downloadUrl: 'https://outside.example/fixture-download',
      dataDirectory: 'C:\\fixture-private-folder\\diagnostics',
    };
    const fetchMock = hostFetch({
      'POST /api/settings/diagnostics': () => reply(bundle),
      'GET /api/settings/diagnostics/diag-20261215': () => {
        if (failDownload) {
          return reply({ error: 'The diagnostics bundle expired.' }, 404, {
            'X-Request-Id': 'req_diag',
          });
        }
        return textReply('{"status":"ready","secret":"fixture-redacted"}');
      },
    });
    const download = captureDownloads();

    renderSettings();
    const section = await waitFor(() => sectionByHeading('Diagnostics'));
    await userEvent.click(
      within(section).getByRole('button', {
        name: 'Create diagnostics bundle',
      }),
    );
    expect(
      await within(section).findByText('Diagnostics bundle created.'),
    ).toBeInTheDocument();
    expect(within(section).getByText('diag-20261215')).toBeInTheDocument();
    expect(
      within(section).queryByText(/fixture-private-folder|outside\.example/),
    ).not.toBeInTheDocument();

    await userEvent.click(
      within(section).getByRole('button', {
        name: 'Download diagnostics bundle',
      }),
    );
    expect(
      await within(section).findByText('Diagnostics bundle downloaded.'),
    ).toBeInTheDocument();
    expect(download.click).toHaveBeenCalled();
    expect(
      fetchMock.mock.calls.some(
        ([url]) => String(url) === '/api/settings/diagnostics/diag-20261215',
      ),
    ).toBe(true);
    expect(
      fetchMock.mock.calls.some(([url]) => String(url).includes('outside.example')),
    ).toBe(false);

    failDownload = true;
    await userEvent.click(
      within(section).getByRole('button', {
        name: 'Download diagnostics bundle',
      }),
    );
    const alert = await within(section).findByRole('alert');
    expect(alert).toHaveTextContent('Diagnostics bundle not downloaded');
    expect(alert).toHaveTextContent('The diagnostics bundle expired.');
    expect(alert).toHaveTextContent('req_diag');
  });

  it('lists, creates once, reveals once, dismisses, and revokes API tokens', async () => {
    type TokenFixture = {
      tokenId: string;
      name: string;
      prefix: string;
      scopes: string[];
      createdAt: string;
      expiresAt: string;
      lastUsedAt: string | null;
      revokedAt: string | null;
      token?: string;
      tokenHash?: string;
    };
    let tokens: TokenFixture[] = [
      {
        tokenId: 'tok-1',
        name: 'ci',
        prefix: 'sf_fixture',
        scopes: ['read', 'run'],
        createdAt: '2026-12-10T00:00:00Z',
        expiresAt: '2027-03-10T00:00:00Z',
        lastUsedAt: null,
        revokedAt: null,
        token: 'fixture-list-token-not-secret',
        tokenHash: 'fixture-token-hash',
      },
    ];
    const createdToken = {
      tokenId: 'tok-2',
      name: 'deploy',
      prefix: 'sf_once',
      token: 'fixture-one-time-token-value',
      scopes: ['read', 'run', 'approve', 'admin'],
      expiresAt: '2027-01-14T00:00:00Z',
    };
    const fetchMock = hostFetch({
      'GET /api/auth/tokens': () => reply(tokens),
      'POST /api/auth/tokens': (init) => {
        const body = JSON.parse(String(init?.body)) as { name: string };
        if (body.name === 'deploy') {
          tokens = [
            ...tokens,
            {
              tokenId: 'tok-2',
              name: 'deploy',
              prefix: 'sf_once',
              scopes: ['read', 'run', 'approve', 'admin'],
              createdAt: '2026-12-15T00:00:00Z',
              expiresAt: '2027-01-14T00:00:00Z',
              lastUsedAt: null,
              revokedAt: null,
            },
          ];
        }
        return reply(createdToken);
      },
      'DELETE /api/auth/tokens/tok-1': () => {
        tokens = tokens.map((token) =>
          token.tokenId === 'tok-1'
            ? { ...token, revokedAt: '2026-12-15T00:00:00Z' }
            : token,
        );
        return reply(null, 204);
      },
    });

    renderSettings();
    const section = await waitFor(() => sectionByHeading('API tokens'));
    expect(await within(section).findByText('ci')).toBeInTheDocument();
    expect(within(section).getByText('sf_fixture…', { exact: false })).toBeInTheDocument();
    expect(
      within(section).queryByText(/fixture-list-token-not-secret|fixture-token-hash/),
    ).not.toBeInTheDocument();

    await userEvent.type(within(section).getByLabelText('Token name'), 'deploy');
    await userEvent.click(
      within(section).getByLabelText('Admin access to the host'),
    );
    await userEvent.type(
      within(section).getByLabelText('Expires in days (optional, default 90)'),
      '30',
    );
    await userEvent.click(
      within(section).getByRole('button', { name: 'Create API token' }),
    );

    expect(
      await within(section).findByText('fixture-one-time-token-value'),
    ).toBeInTheDocument();
    expect(
      within(section).getByText('Copy this token now. It is shown once.'),
    ).toBeInTheDocument();
    await waitFor(() =>
      expect(within(section).getAllByText('deploy').length).toBeGreaterThan(0),
    );
    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/auth/tokens',
        expect.objectContaining({
          method: 'POST',
          body: JSON.stringify({
            name: 'deploy',
            scopes: ['read', 'run', 'approve', 'admin'],
            expiresInDays: 30,
          }),
        }),
      ),
    );

    await userEvent.click(
      within(section).getByRole('button', { name: 'Dismiss token' }),
    );
    expect(
      within(section).queryByText('fixture-one-time-token-value'),
    ).not.toBeInTheDocument();

    await userEvent.click(
      within(section).getByRole('button', { name: 'Revoke token ci' }),
    );
    const dialog = screen.getByRole('dialog', { name: 'Revoke API token' });
    expect(dialog).toHaveTextContent('Request');
    await userEvent.click(
      within(dialog).getByRole('button', { name: 'Revoke token' }),
    );
    expect(
      await within(section).findByText('Token ci revoked.'),
    ).toBeInTheDocument();
    await waitFor(() =>
      expect(
        fetchMock.mock.calls.filter(
          ([url, init]) =>
            String(url) === '/api/auth/tokens/tok-1' &&
            (init as RequestInit | undefined)?.method === 'DELETE',
        ),
      ).toHaveLength(1),
    );
    expect(
      within(section).queryByRole('button', { name: 'Revoke token ci' }),
    ).not.toBeInTheDocument();
  });

  it('validates API token input before sending', async () => {
    const fetchMock = hostFetch();
    renderSettings();
    const section = await waitFor(() => sectionByHeading('API tokens'));
    await userEvent.click(
      within(section).getByRole('button', { name: 'Create API token' }),
    );
    expect(await within(section).findByRole('alert')).toHaveTextContent(
      'Enter a token name.',
    );

    await userEvent.type(within(section).getByLabelText('Token name'), 'ci');
    await userEvent.type(
      within(section).getByLabelText('Expires in days (optional, default 90)'),
      '0',
    );
    await userEvent.click(
      within(section).getByRole('button', { name: 'Create API token' }),
    );
    expect(await within(section).findByRole('alert')).toHaveTextContent(
      'Token expiry must be between 1 and 3650 days.',
    );
    expect(
      fetchMock.mock.calls.filter(
        ([url, init]) =>
          String(url) === '/api/auth/tokens' &&
          (init as RequestInit | undefined)?.method === 'POST',
      ),
    ).toHaveLength(0);
  });

  it('asks for confirmation before revoking a device session', async () => {
    let devices = [
      {
        id: 'dev-1',
        actor: 'tablet',
        scopes: ['read', 'run'],
        createdAt: '2026-12-01T00:00:00Z',
        expiresAt: '2027-01-01T00:00:00Z',
        revokedAt: null,
      },
    ];
    const fetchMock = hostFetch({
      'GET /api/auth/devices': () => reply(devices),
      'DELETE /api/auth/devices/dev-1': () => {
        devices = [];
        return reply(null, 204);
      },
    });

    renderSettings();
    await screen.findByRole('heading', { name: 'Devices' });
    await userEvent.click(
      await screen.findByRole('button', { name: 'Revoke' }),
    );
    const dialog = screen.getByRole('dialog', { name: 'Revoke device' });
    expect(dialog).toHaveTextContent('tablet');
    await userEvent.click(
      within(dialog).getByRole('button', { name: 'Revoke device' }),
    );
    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/auth/devices/dev-1',
        expect.objectContaining({ method: 'DELETE' }),
      ),
    );
    await waitFor(() =>
      expect(
        screen.queryByRole('dialog', { name: 'Revoke device' }),
      ).not.toBeInTheDocument(),
    );
  });

  it('hides admin actions and names the permission for a non-admin session', async () => {
    hostFetch({
      'GET /api/auth/me': () =>
        reply({
          mode: 'Network',
          actor: 'tablet',
          scopes: ['read', 'run'],
          kind: 'device',
        }),
      'GET /api/settings/providers': () =>
        reply({
          providers: [
            {
              providerId: 'local-a',
              enabled: true,
              verified: true,
              modelCount: 1,
              apiKeySet: true,
              apiKeySource: 'environment',
              restartRequired: false,
              warning: null,
            },
          ],
        }),
    });

    renderSettings();
    await waitFor(() => sectionByHeading('Host settings'));
    expect(
      await screen.findByText('Permission required'),
    ).toBeInTheDocument();
    expect(
      await screen.findByText(
        'Changing host settings needs the admin scope. This session has: read, run.',
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        'Provider management needs the admin scope. This session has: read, run.',
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        'Certificate management needs the admin scope. This session has: read, run.',
      ),
    ).toBeInTheDocument();
    expect(
      await screen.findByText('local-a'),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Verify local-a' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Enable local-a' }),
    ).not.toBeInTheDocument();
    expect(
      screen.getByText(
        'Creating a backup needs the admin scope. This session has: read, run.',
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        'Creating or downloading a diagnostics bundle needs the admin scope. This session has: read, run.',
      ),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Save host settings' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Create backup' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Create diagnostics bundle' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Generate certificate' }),
    ).not.toBeInTheDocument();
    expect(screen.queryByLabelText('Certificate PEM')).not.toBeInTheDocument();
    expect(
      screen.queryByRole('heading', { name: 'API tokens' }),
    ).not.toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Devices' })).not.toBeInTheDocument();
  });
});
