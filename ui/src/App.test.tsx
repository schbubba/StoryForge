import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { reply } from './test/reply';
import App from './App';

afterEach(() => vi.unstubAllGlobals());

describe('App', () => {
  it('shows a not-found page inside the app shell', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue(
        reply({ mode: 'local', actor: 'local', scopes: ['admin'], kind: 'owner' }),
      ),
    );

    render(
      <MemoryRouter initialEntries={['/missing-page']}>
        <App />
      </MemoryRouter>,
    );

    expect(
      await screen.findByRole('heading', { name: 'Page not found' }),
    ).toBeInTheDocument();
    expect(screen.getByRole('navigation', { name: 'Primary navigation' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Skip to main content' })).toHaveAttribute(
      'href',
      '#main-content',
    );
  });

  it('returns to sign-in with an expiry notice after a mid-session 401', async () => {
    const identity = {
      mode: 'Network',
      actor: 'owner',
      scopes: ['read', 'run', 'admin'],
      kind: 'owner',
    };
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
        if (url === '/api/auth/me') {
          return Promise.resolve(reply(identity));
        }
        if (url === '/api/info') {
          return Promise.resolve(
            reply({
              product: 'StoryForge',
              version: '1.0.0',
              securityMode: 'network',
              capabilities: ['runs'],
            }),
          );
        }
        if (url === '/openapi.app.json') {
          return Promise.resolve(reply({ info: { title: 'StoryForge', version: '1.0.0' } }));
        }
        if (url === '/api/health/ready/summary') {
          return Promise.resolve(reply({ status: 'degraded' }));
        }
        if (url === '/api/health/ready' || url === '/api/auth/devices') {
          return Promise.resolve(reply({ error: 'Authentication required.' }, 401));
        }
        return Promise.reject(new Error(`Unexpected request: ${url}`));
      }),
    );

    render(
      <MemoryRouter initialEntries={['/settings']}>
        <App />
      </MemoryRouter>,
    );

    expect(
      await screen.findByText('Your session expired. Sign in again to continue.'),
    ).toBeInTheDocument();
    expect(await screen.findByRole('button', { name: 'Sign in' })).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Settings' })).not.toBeInTheDocument();
  });

  it('applies explicit permissions from the session to routed controls', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
        if (url === '/api/auth/me') {
          return Promise.resolve(
            reply({
              mode: 'Network',
              actor: 'viewer',
              scopes: ['read', 'run', 'admin'],
              permissions: ['project.read'],
              kind: 'user',
            }),
          );
        }
        if (url.startsWith('/api/projects?')) {
          return Promise.resolve(reply([]));
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      }),
    );

    render(
      <MemoryRouter initialEntries={['/projects']}>
        <App />
      </MemoryRouter>,
    );

    expect(
      await screen.findByText(
        'Creating a project needs the project.create permission.',
      ),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Create project' }),
    ).not.toBeInTheDocument();
  });

  it('navigates the primary routes with one h1, empty states and route focus', async () => {
    const user = userEvent.setup();
    const identity = {
      mode: 'Network',
      actor: 'owner',
      scopes: ['read', 'run', 'approve', 'admin'],
      kind: 'owner',
    };
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
        if (url === '/api/auth/me') {
          return Promise.resolve(reply(identity));
        }
        if (url === '/openapi.app.json') {
          return Promise.resolve(
            reply({ info: { title: 'StoryForge', version: '1.0.0' } }),
          );
        }
        if (url === '/api/info') {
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
            reply({ status: 'ready', checks: [] }),
          );
        }
        if (url === '/api/health/ready/summary') {
          return Promise.resolve(reply({ status: 'ready' }));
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
        if (url.startsWith('/api/diagnostics/occurrences')) {
          return Promise.resolve(
            reply({ items: [], total: 0, limit: 50, offset: 0, runtimeUnavailable: false }),
          );
        }
        if (url === '/api/auth/tokens' || url === '/api/auth/devices') {
          return Promise.resolve(reply([]));
        }
        if (url === '/api/workflows') {
          return Promise.resolve(reply({ packages: [], diagnostics: [] }));
        }
        if (
          url.startsWith('/api/projects') ||
          url.startsWith('/api/runs') ||
          url.startsWith('/api/batches')
        ) {
          return Promise.resolve(reply([]));
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/']}>
        <App />
      </MemoryRouter>,
    );

    expect(
      await screen.findByRole('heading', { level: 1, name: 'Workflows' }),
    ).toBeInTheDocument();
    const nav = screen.getByRole('navigation', { name: 'Primary navigation' });
    const routes: Array<[string, string]> = [
      ['Projects', 'Projects'],
      ['Artifacts', 'Artifacts'],
      ['Runs', 'Runs'],
      ['Approvals', 'Approvals'],
      ['Batches', 'Batches'],
      ['Settings', 'Settings'],
      ['Workflows', 'Workflows'],
    ];

    for (const [linkName, heading] of routes) {
      await user.click(within(nav).getByRole('link', { name: linkName }));
      expect(
        await screen.findByRole('heading', { level: 1, name: heading }),
      ).toBeInTheDocument();
      expect(screen.getAllByRole('heading', { level: 1 })).toHaveLength(1);
      await waitFor(() => expect(screen.getByRole('main')).toHaveFocus());
    }
    expect(
      fetchMock.mock.calls.filter(
        ([input]) => String(input) === '/api/auth/me',
      ),
    ).toHaveLength(1);
  });
});
