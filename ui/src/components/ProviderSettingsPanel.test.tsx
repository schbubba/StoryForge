import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { reply } from '../test/reply';
import { SessionPermissionsProvider } from '../lib/sessionPermissions';
import { ProviderSettingsPanel } from './ProviderSettingsPanel';

const secret = 'sk-new-provider-secret';
const bothSourcesWarning =
  'A managed credential is in use; the environment credential is ignored.';
const fallbackWarning =
  'The managed credential was removed; the environment credential is now in use.';

function provider(overrides: Record<string, unknown> = {}) {
  return {
    providerId: 'local-a',
    enabled: true,
    verified: true,
    modelCount: 1,
    apiKeySet: true,
    apiKeySource: 'managed',
    restartRequired: false,
    warning: null,
    apiKey: 'fixture-provider-key-not-real',
    ...overrides,
  };
}

function renderPanel(scopes = ['read', 'admin']) {
  return render(
    <SessionPermissionsProvider identity={{ actor: 'owner', scopes }}>
      <ProviderSettingsPanel />
    </SessionPermissionsProvider>,
  );
}

function providerSection() {
  const heading = screen.getByRole('heading', { name: 'Providers' });
  return heading.closest('section') as HTMLElement;
}

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  localStorage.clear();
  sessionStorage.clear();
});

describe('ProviderSettingsPanel credentials', () => {
  it('shows key state, source, restart state and warning without prefilling', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/settings/providers') {
        return Promise.resolve(
          reply({
            providers: [
              provider({ restartRequired: true, warning: bothSourcesWarning }),
            ],
          }),
        );
      }
      return Promise.reject(new Error(`Unexpected request: ${url}`));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPanel();
    const section = await waitFor(providerSection);

    expect(await within(section).findByText('local-a')).toBeInTheDocument();
    expect(within(section).getByText('API key set')).toBeInTheDocument();
    expect(within(section).getByText('Source: managed')).toBeInTheDocument();
    expect(within(section).getByText('Restart pending')).toBeInTheDocument();
    expect(within(section).getByText(bothSourcesWarning)).toBeInTheDocument();
    expect(
      within(section).getByText(
        'Restart required. The credential change is not active until the runtime restarts. Then use Verify.',
      ),
    ).toBeInTheDocument();
    const input = within(section).getByLabelText('New API key for local-a');
    expect(input).toHaveValue('');
    expect(input).toHaveAttribute('type', 'password');
    expect(input).toHaveAttribute('autocomplete', 'new-password');
    expect(document.body.textContent).not.toContain(
      'fixture-provider-key-not-real',
    );
  });

  it('saves a key, clears the input and shows the new restart notice', async () => {
    const bodies: unknown[] = [];
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/settings/providers') {
          return Promise.resolve(reply({ providers: [provider()] }));
        }
        if (
          url === '/api/settings/providers/local-a/credential' &&
          init?.method === 'PUT'
        ) {
          bodies.push(JSON.parse(String(init.body)));
          return Promise.resolve(
            reply({
              providerId: 'local-a',
              apiKeySet: true,
              apiKeySource: 'managed',
              restartRequired: true,
              warning: bothSourcesWarning,
            }),
          );
        }
        return Promise.reject(new Error(`Unexpected request: ${url}`));
      },
    );
    vi.stubGlobal('fetch', fetchMock);
    const storageSpy = vi.spyOn(Storage.prototype, 'setItem');

    renderPanel();
    const section = await waitFor(providerSection);
    const input = await within(section).findByLabelText(
      'New API key for local-a',
    );
    await userEvent.type(input, secret);
    await userEvent.click(
      within(section).getByRole('button', {
        name: 'Save API key for local-a',
      }),
    );

    await waitFor(() => expect(bodies).toHaveLength(1));
    expect(bodies[0]).toEqual({ apiKey: secret });
    expect(input).toHaveValue('');
    expect(
      await within(section).findByText('API key saved for local-a. Restart the runtime before you verify this provider.'),
    ).toBeInTheDocument();
    expect(within(section).getByText('Restart pending')).toBeInTheDocument();
    expect(
      within(section).getByText(
        'Restart required. The credential change is not active until the runtime restarts. Then use Verify.',
      ),
    ).toBeInTheDocument();
    expect(within(section).getByText(bothSourcesWarning)).toBeInTheDocument();
    expect(within(section).getByText('Not verified')).toBeInTheDocument();
    expect(document.body.textContent).not.toContain(secret);
    expect(storageSpy).not.toHaveBeenCalled();
  });

  it('keeps the visible pending label in the accessible name while a key saves', async () => {
    const deferred: { resolve?: () => void } = {};
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/settings/providers') {
          return Promise.resolve(reply({ providers: [provider()] }));
        }
        if (
          url === '/api/settings/providers/local-a/credential' &&
          init?.method === 'PUT'
        ) {
          return new Promise<Response>((resolve) => {
            deferred.resolve = () =>
              resolve(
                reply({
                  providerId: 'local-a',
                  apiKeySet: true,
                  apiKeySource: 'managed',
                  restartRequired: false,
                  warning: null,
                }),
              );
          });
        }
        return Promise.reject(new Error(`Unexpected request: ${url}`));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderPanel();
    const section = await waitFor(providerSection);
    const input = await within(section).findByLabelText(
      'New API key for local-a',
    );
    await userEvent.type(input, secret);
    await userEvent.click(
      within(section).getByRole('button', {
        name: 'Save API key for local-a',
      }),
    );
    const pending = await within(section).findByRole('button', {
      name: 'Saving… API key for local-a',
    });
    expect(pending).toHaveTextContent('Saving…');
    expect(pending).toHaveAttribute('aria-busy', 'true');

    await act(async () => {
      deferred.resolve?.();
    });
    expect(
      await within(section).findByText(
        'API key saved for local-a. Use Verify to test the connection.',
      ),
    ).toBeInTheDocument();
  });

  it('warns before removing a managed key with an environment fallback', async () => {
    const bodies: unknown[] = [];
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/settings/providers') {
          return Promise.resolve(
            reply({ providers: [provider({ warning: bothSourcesWarning })] }),
          );
        }
        if (
          url === '/api/settings/providers/local-a/credential' &&
          init?.method === 'PUT'
        ) {
          bodies.push(JSON.parse(String(init.body)));
          return Promise.resolve(
            reply({
              providerId: 'local-a',
              apiKeySet: true,
              apiKeySource: 'environment',
              restartRequired: false,
              warning: fallbackWarning,
            }),
          );
        }
        return Promise.reject(new Error(`Unexpected request: ${url}`));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderPanel();
    const section = await waitFor(providerSection);
    await within(section).findByText('local-a');

    await userEvent.click(
      within(section).getByRole('button', {
        name: 'Remove API key for local-a',
      }),
    );
    const dialog = await screen.findByRole('dialog', {
      name: 'Remove managed API key',
    });
    expect(
      within(dialog).getByText(/An environment credential is also present/),
    ).toBeInTheDocument();
    expect(bodies).toHaveLength(0);

    await userEvent.click(
      within(dialog).getByRole('button', { name: 'Cancel' }),
    );
    expect(
      screen.queryByRole('dialog', { name: 'Remove managed API key' }),
    ).not.toBeInTheDocument();
    expect(bodies).toHaveLength(0);

    await userEvent.click(
      within(section).getByRole('button', {
        name: 'Remove API key for local-a',
      }),
    );
    const confirm = await screen.findByRole('dialog', {
      name: 'Remove managed API key',
    });
    await userEvent.click(
      within(confirm).getByRole('button', { name: 'Remove API key' }),
    );

    await waitFor(() => expect(bodies).toHaveLength(1));
    expect(bodies[0]).toEqual({ apiKey: null });
    expect(
      await within(section).findByText('Source: environment'),
    ).toBeInTheDocument();
    expect(within(section).getByText('Not verified')).toBeInTheDocument();
    expect(within(section).getByText(fallbackWarning)).toBeInTheDocument();
    expect(
      within(section).getByText(
        'Managed API key removed for local-a. The environment credential is now in use. Use Verify to test the connection.',
      ),
    ).toBeInTheDocument();
    expect(
      within(section).getByRole('button', {
        name: 'Remove API key for local-a',
      }),
    ).toBeDisabled();
  });

  it('submits with the keyboard and redacts the key from errors', async () => {
    let bodies = 0;
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/settings/providers') {
          return Promise.resolve(reply({ providers: [provider()] }));
        }
        if (
          url === '/api/settings/providers/local-a/credential' &&
          init?.method === 'PUT'
        ) {
          bodies += 1;
          return Promise.resolve(
            reply(
              { error: `The key ${secret} was rejected.` },
              400,
              { 'X-Request-Id': 'req_secret' },
            ),
          );
        }
        return Promise.reject(new Error(`Unexpected request: ${url}`));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderPanel();
    const section = await waitFor(providerSection);
    const input = await within(section).findByLabelText(
      'New API key for local-a',
    );
    await userEvent.type(input, `${secret}{Enter}`);

    const alert = await within(section).findByRole('alert');
    expect(bodies).toBe(1);
    expect(alert).toHaveTextContent('Provider action failed');
    expect(alert).toHaveTextContent('The key [redacted] was rejected.');
    expect(alert).toHaveTextContent('req_secret');
    expect(alert).not.toHaveTextContent(secret);
    expect(input).toHaveValue('');
    expect(document.body.textContent).not.toContain(secret);
  });

  it('saves a live-rotated key without a restart notice and starts from unset', async () => {
    const bodies: unknown[] = [];
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/settings/providers') {
          return Promise.resolve(
            reply({
              providers: [
                provider({
                  apiKeySet: false,
                  apiKeySource: 'unset',
                  warning: null,
                }),
              ],
            }),
          );
        }
        if (
          url === '/api/settings/providers/local-a/credential' &&
          init?.method === 'PUT'
        ) {
          bodies.push(JSON.parse(String(init.body)));
          return Promise.resolve(
            reply({
              providerId: 'local-a',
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
    const section = await waitFor(providerSection);
    expect(await within(section).findByText('API key not set')).toBeInTheDocument();
    expect(within(section).getByText('Source: unset')).toBeInTheDocument();
    expect(
      within(section).getByRole('button', {
        name: 'Remove API key for local-a',
      }),
    ).toBeDisabled();

    const input = within(section).getByLabelText('New API key for local-a');
    await userEvent.type(input, secret);
    await userEvent.click(
      within(section).getByRole('button', {
        name: 'Save API key for local-a',
      }),
    );

    await waitFor(() => expect(bodies).toHaveLength(1));
    expect(bodies[0]).toEqual({ apiKey: secret });
    expect(input).toHaveValue('');
    expect(
      await within(section).findByText(
        'API key saved for local-a. Use Verify to test the connection.',
      ),
    ).toBeInTheDocument();
    expect(within(section).getByText('API key set')).toBeInTheDocument();
    expect(within(section).getByText('Source: managed')).toBeInTheDocument();
    expect(within(section).queryByText('Restart pending')).not.toBeInTheDocument();
    expect(
      within(section).queryByText(
        'Restart required. The credential change is not active until the runtime restarts. Then use Verify.',
      ),
    ).not.toBeInTheDocument();
  });

  it('confirms removal of a managed key even when no warning is present', async () => {
    const bodies: unknown[] = [];
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/settings/providers') {
          return Promise.resolve(
            reply({ providers: [provider({ warning: null })] }),
          );
        }
        if (
          url === '/api/settings/providers/local-a/credential' &&
          init?.method === 'PUT'
        ) {
          bodies.push(JSON.parse(String(init.body)));
          return Promise.resolve(
            reply({
              providerId: 'local-a',
              apiKeySet: false,
              apiKeySource: 'unset',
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
    const section = await waitFor(providerSection);
    await within(section).findByText('local-a');

    await userEvent.click(
      within(section).getByRole('button', {
        name: 'Remove API key for local-a',
      }),
    );
    const dialog = await screen.findByRole('dialog', {
      name: 'Remove managed API key',
    });
    expect(
      within(dialog).getByText(
        /If an environment credential is also present, it will become active/,
      ),
    ).toBeInTheDocument();
    expect(bodies).toHaveLength(0);

    await userEvent.click(
      within(dialog).getByRole('button', { name: 'Remove API key' }),
    );
    await waitFor(() => expect(bodies).toHaveLength(1));
    expect(bodies[0]).toEqual({ apiKey: null });
    expect(
      await within(section).findByText('API key not set'),
    ).toBeInTheDocument();
    expect(
      within(section).getByText('Source: unset'),
    ).toBeInTheDocument();
  });

  it('ignores a second action while a provider action is busy', async () => {
    let resolveVerify: (value: Response) => void = () => {};
    const verifyResponse = new Promise<Response>((resolve) => {
      resolveVerify = resolve;
    });
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/settings/providers') {
        return Promise.resolve(reply({ providers: [provider()] }));
      }
      if (url === '/api/settings/providers/local-a/verify') {
        return verifyResponse;
      }
      return Promise.reject(new Error(`Unexpected request: ${url}`));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPanel();
    const section = await waitFor(providerSection);
    const verifyButton = await within(section).findByRole('button', {
      name: 'Verify local-a',
    });
    act(() => {
      verifyButton.click();
      verifyButton.click();
    });
    expect(
      fetchMock.mock.calls.filter(
        ([url]) => String(url) === '/api/settings/providers/local-a/verify',
      ),
    ).toHaveLength(1);

    resolveVerify(
      reply({
        providerId: 'local-a',
        baseUrl: 'https://provider.test/v1',
        healthMethod: 'GET',
        healthPath: '/health',
        statusCode: 200,
        latencyMs: 1.5,
        verifiedAt: '2026-12-15T00:00:00Z',
      }),
    );
    expect(
      await within(section).findByText('Provider local-a verified.'),
    ).toBeInTheDocument();
  });

  it('closes the remove dialog and shows an error when removal fails', async () => {
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/settings/providers') {
          return Promise.resolve(reply({ providers: [provider()] }));
        }
        if (
          url === '/api/settings/providers/local-a/credential' &&
          init?.method === 'PUT'
        ) {
          return Promise.resolve(
            reply({ error: 'Cannot remove key.' }, 500, {
              'X-Request-Id': 'req_remove',
            }),
          );
        }
        return Promise.reject(new Error(`Unexpected request: ${url}`));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderPanel();
    const section = await waitFor(providerSection);
    await within(section).findByText('local-a');
    await userEvent.click(
      within(section).getByRole('button', {
        name: 'Remove API key for local-a',
      }),
    );
    const dialog = await screen.findByRole('dialog', {
      name: 'Remove managed API key',
    });
    await userEvent.click(
      within(dialog).getByRole('button', { name: 'Remove API key' }),
    );

    const alert = await within(section).findByRole('alert');
    expect(alert).toHaveTextContent('Provider action failed');
    expect(alert).toHaveTextContent('Cannot remove key.');
    expect(alert).toHaveTextContent('req_remove');
    expect(
      screen.queryByRole('dialog', { name: 'Remove managed API key' }),
    ).not.toBeInTheDocument();
    expect(within(section).getByText('Source: managed')).toBeInTheDocument();
  });

  it('retries a failed model list load', async () => {
    let failModels = true;
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/settings/providers') {
        return Promise.resolve(reply({ providers: [provider()] }));
      }
      if (url === '/api/settings/providers/local-a/models') {
        if (failModels) {
          return Promise.resolve(
            reply({ error: 'Model list failed.' }, 500, {
              'X-Request-Id': 'req_models',
            }),
          );
        }
        return Promise.resolve(
          reply({
            providerId: 'local-a',
            models: [
              {
                providerId: 'local-a',
                modelId: 'm1',
                state: 'not_loaded',
                capabilities: ['text'],
                modelPath: 'C:\\fixture-private-folder\\model.bin',
              },
            ],
          }),
        );
      }
      return Promise.reject(new Error(`Unexpected request: ${url}`));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPanel();
    const section = await waitFor(providerSection);
    await userEvent.click(
      within(section).getByRole('button', {
        name: 'Inspect models for local-a',
      }),
    );
    const alert = await within(section).findByRole('alert');
    expect(alert).toHaveTextContent('Model list failed.');
    expect(alert).toHaveTextContent('req_models');

    failModels = false;
    await userEvent.click(
      within(alert).getByRole('button', { name: 'Try again' }),
    );
    expect(await within(section).findByText('m1')).toBeInTheDocument();
    expect(within(section).queryByRole('alert')).not.toBeInTheDocument();
  });

  it('hides credential editing for a read-only session', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
        if (url === '/api/settings/providers') {
          return Promise.resolve(reply({ providers: [provider()] }));
        }
        return Promise.reject(new Error(`Unexpected request: ${url}`));
      }),
    );

    renderPanel(['read']);
    const section = await waitFor(providerSection);

    expect(await within(section).findByText('API key set')).toBeInTheDocument();
    expect(within(section).getByText('Source: managed')).toBeInTheDocument();
    expect(
      within(section).queryByLabelText('New API key for local-a'),
    ).not.toBeInTheDocument();
    expect(
      within(section).queryByRole('button', { name: 'Save API key for local-a' }),
    ).not.toBeInTheDocument();
    expect(
      within(section).queryByRole('button', {
        name: 'Remove API key for local-a',
      }),
    ).not.toBeInTheDocument();
  });
});
