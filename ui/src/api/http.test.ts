import { afterEach, describe, expect, it, vi } from 'vitest';
import { api } from './client';
import { onSessionExpired } from './session';
import { reply } from '../test/reply';

afterEach(() => vi.unstubAllGlobals());

describe('API HTTP transport', () => {
  it('builds the same API error fields for JSON responses through request and requestText', async () => {
    const problem = {
      error: 'Export blocked.',
      diagnostics: [{ message: 'Missing approval.' }],
      blockingRunIds: ['run_1'],
      blockers: [{ code: 'qa_gate' }],
    };
    const fetchMock = vi.fn(() =>
      Promise.resolve(
        new Response(JSON.stringify(problem), {
          status: 409,
          headers: {
            'Content-Type': 'application/json',
            'X-Request-Id': 'req_shared',
          },
        }),
      ),
    );
    vi.stubGlobal('fetch', fetchMock);

    await expect(api.info()).rejects.toMatchObject({
      name: 'ApiError',
      message: 'Export blocked.',
      status: 409,
      diagnostics: problem.diagnostics,
      blockingRunIds: problem.blockingRunIds,
      blockers: problem.blockers,
      requestId: 'req_shared',
    });
    await expect(api.downloadLocalCa()).rejects.toMatchObject({
      name: 'ApiError',
      message: 'Export blocked.',
      status: 409,
      diagnostics: problem.diagnostics,
      blockingRunIds: problem.blockingRunIds,
      blockers: problem.blockers,
      requestId: 'req_shared',
    });
    expect(fetchMock).toHaveBeenCalledTimes(2);
  });

  it('uses the status fallback for non-JSON error bodies through both transports', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(() => Promise.resolve(new Response('Bad gateway', { status: 502 }))),
    );

    await expect(api.info()).rejects.toMatchObject({
      message: 'Request failed with status 502.',
      status: 502,
    });
    await expect(api.downloadLocalCa()).rejects.toMatchObject({
      message: 'Request failed with status 502.',
      status: 502,
    });
  });

  it('notifies expiry on protected 401 responses but not on auth routes', async () => {
    const listener = vi.fn();
    const stop = onSessionExpired(listener);
    vi.stubGlobal(
      'fetch',
      vi.fn(() => Promise.resolve(reply({ error: 'Sign in again.' }, 401))),
    );

    try {
      await expect(api.info()).rejects.toMatchObject({ status: 401 });
      expect(listener).toHaveBeenCalledTimes(1);
      await expect(api.downloadLocalCa()).rejects.toMatchObject({ status: 401 });
      expect(listener).toHaveBeenCalledTimes(2);
      await expect(api.me()).rejects.toMatchObject({ status: 401 });
      expect(listener).toHaveBeenCalledTimes(2);
    } finally {
      stop();
    }
  });
});
