import { afterEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
import { ApiError, api } from '../api/client';
import { onSessionExpired } from '../api/session';
import { reply } from '../test/reply';
import { ErrorNotice, errorState } from './Feedback';

afterEach(() => vi.unstubAllGlobals());

describe('ErrorNotice', () => {
  it('shows the request id and retries the failed request', () => {
    const retry = vi.fn();
    render(
      <ErrorNotice
        error={errorState(new ApiError('Host is busy.', 503, [], [], 'req_42'), retry)}
      />,
    );

    expect(screen.getByRole('alert')).toHaveTextContent('Host is busy.');
    expect(screen.getByText('req_42')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(retry).toHaveBeenCalledOnce();
  });
});

describe('API client errors', () => {
  it('captures the response request id', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue(
        new Response(JSON.stringify({ error: 'Host failed.' }), {
          status: 500,
          headers: { 'Content-Type': 'application/json', 'X-Request-Id': 'req_header' },
        }),
      ),
    );

    await expect(api.info()).rejects.toMatchObject({
      message: 'Host failed.',
      status: 500,
      requestId: 'req_header',
    });
  });

  it('explains a scope error with the current session scopes', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
        if (url === '/api/auth/me') {
          return Promise.resolve(
            reply({ mode: 'Network', actor: 'tablet', scopes: ['read', 'run'], kind: 'device' }),
          );
        }
        return Promise.reject(new Error(`Unexpected request: ${url}`));
      }),
    );

    await api.me();
    render(
      <ErrorNotice
        error={errorState(new ApiError('The credential lacks this scope.', 403))}
      />,
    );

    expect(screen.getByRole('alert')).toHaveTextContent('Current scopes: read, run.');
  });

  it('sends the password change body and does not expire the session on a wrong current password', async () => {
    const listener = vi.fn();
    const stop = onSessionExpired(listener);
    const fetchMock = vi.fn().mockResolvedValue(
      reply({ error: 'The current password is wrong.' }, 401),
    );
    vi.stubGlobal('fetch', fetchMock);

    try {
      await expect(api.changePassword('wrong', 'new-secret-1234')).rejects.toMatchObject({
        status: 401,
      });
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/auth/password',
        expect.objectContaining({
          method: 'POST',
          body: JSON.stringify({
            currentPassword: 'wrong',
            newPassword: 'new-secret-1234',
          }),
        }),
      );
      expect(listener).not.toHaveBeenCalled();
    } finally {
      stop();
    }
  });
});
