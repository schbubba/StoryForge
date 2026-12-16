import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { reply } from '../test/reply';
import { LoginPage } from './LoginPage';

afterEach(() => vi.unstubAllGlobals());

async function submitLogin() {
  render(<LoginPage />);
  await userEvent.type(screen.getByLabelText('Password'), 'secret');
  await userEvent.click(screen.getByRole('button', { name: 'Sign in' }));
}

describe('LoginPage', () => {
  it('shows the host lockout message', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue(
        reply({ error: 'Too many failed attempts. Try again shortly.' }, 401),
      ),
    );

    await submitLogin();

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Too many failed attempts. Try again shortly.',
    );
  });

  it('shows the wrong-password message when a 401 has no message', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(reply({}, 401)));

    await submitLogin();

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'The name or password is wrong.',
    );
  });

  it('says when the host cannot be reached', async () => {
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new Error('offline')));

    await submitLogin();

    expect(await screen.findByRole('alert')).toHaveTextContent('Cannot reach the host.');
  });

  it('shows host information and readiness on the sign-in screen', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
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
        if (url === '/api/health/ready/summary') {
          return Promise.resolve(reply({ status: 'ready' }));
        }
        return Promise.reject(new Error(`Unexpected request: ${url}`));
      }),
    );

    render(<LoginPage />);

    expect(await screen.findByText('StoryForge 1.0.0 · network access')).toBeInTheDocument();
    expect(await screen.findByText('Ready')).toBeInTheDocument();
  });

  it('shows degraded readiness from the public summary before sign-in', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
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
        if (url === '/api/health/ready/summary') {
          return Promise.resolve(reply({ status: 'degraded' }));
        }
        return Promise.reject(new Error(`Unexpected request: ${url}`));
      }),
    );

    render(<LoginPage />);

    expect(await screen.findByText('Degraded')).toBeInTheDocument();
    expect(screen.queryByText(/Sign in to check readiness/i)).not.toBeInTheDocument();
  });

  it('requires the owner name and password before signing in', async () => {
    const fetchMock = vi.fn().mockRejectedValue(new Error('offline'));
    vi.stubGlobal('fetch', fetchMock);

    render(<LoginPage />);
    await userEvent.clear(screen.getByLabelText('Owner name'));
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Enter the owner name and password.',
    );
    expect(fetchMock).not.toHaveBeenCalledWith('/api/auth/login', expect.anything());
  });

  it('shows the expired-session notice above the form', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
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
        if (url === '/api/health/ready/summary') {
          return Promise.resolve(reply({ status: 'ready' }));
        }
        return Promise.reject(new Error(`Unexpected request: ${url}`));
      }),
    );

    render(<LoginPage notice="Your session expired. Sign in again to continue." />);

    expect(
      screen.getByText('Your session expired. Sign in again to continue.'),
    ).toBeInTheDocument();
    expect(await screen.findByText('Ready')).toBeInTheDocument();
  });

  it('supports keyboard traversal of the labeled sign-in controls', async () => {
    const user = userEvent.setup();
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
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
        if (url === '/api/health/ready/summary') {
          return Promise.resolve(reply({ status: 'ready' }));
        }
        return Promise.reject(new Error(`Unexpected request: ${url}`));
      }),
    );

    render(<LoginPage />);
    await screen.findByText('StoryForge 1.0.0 · network access');

    const name = screen.getByLabelText('Owner name');
    const password = screen.getByLabelText('Password');
    const submit = screen.getByRole('button', { name: 'Sign in' });

    await user.tab();
    expect(name).toHaveFocus();
    await user.tab();
    expect(password).toHaveFocus();
    await user.tab();
    expect(submit).toHaveFocus();
  });
});
