import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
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
});
