import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { DiagnosticOccurrence } from '../../api/client';
import { reply } from '../../test/reply';
import { useDiagnosticOccurrences } from './useDiagnosticOccurrences';

function occurrence(
  overrides: Partial<DiagnosticOccurrence> = {},
): DiagnosticOccurrence {
  return {
    occurrenceId: 'occ_1',
    timestamp: '2026-12-18T10:00:00Z',
    severity: 'error',
    code: 'provider.unavailable',
    category: 'provider',
    sourceBoundary: 'workflow.runtime',
    operation: 'workflow.step.execute',
    message: 'Provider unavailable.',
    traceId: 'trace-1',
    requestId: 'req-1',
    parentOccurrenceId: null,
    runId: null,
    stepId: null,
    attempt: null,
    projectId: null,
    workflowId: null,
    workflowVersion: null,
    providerId: null,
    modelId: null,
    integrationId: null,
    connectionId: null,
    retryable: null,
    fingerprint: 'v1:0123456789abcdef0123456789abcdef',
    fingerprintVersion: 'v1',
    details: null,
    exceptionType: null,
    ...overrides,
  };
}

function deferred<T>() {
  let resolve!: (value: T) => void;
  let reject!: (reason?: unknown) => void;
  const promise = new Promise<T>((res, rej) => {
    resolve = res;
    reject = rej;
  });
  return { promise, resolve, reject };
}

function Harness() {
  const controller = useDiagnosticOccurrences();
  return (
    <div>
      <button type="button" onClick={() => controller.loadPage(50)}>
        Next page
      </button>
      <button type="button" onClick={() => controller.refresh()}>
        Refresh
      </button>
      <button type="button" onClick={() => void controller.openDetail('old')}>
        Open old
      </button>
      <button type="button" onClick={() => void controller.openDetail('new')}>
        Open new
      </button>
      <p data-testid="items">
        {controller.items?.map((item) => item.message).join(',') ?? 'loading'}
      </p>
      <p data-testid="offset">{controller.offset}</p>
      <p data-testid="loading">{String(controller.loading)}</p>
      <p data-testid="selected">{controller.selectedId ?? 'none'}</p>
      <p data-testid="detail">{controller.detail?.message ?? 'none'}</p>
    </div>
  );
}

afterEach(() => {
  vi.unstubAllGlobals();
});

describe('useDiagnosticOccurrences', () => {
  it('ignores stale list responses and keeps the newest page', async () => {
    const initial = deferred<Response>();
    const page = deferred<Response>();
    const refresh = deferred<Response>();
    let listCalls = 0;
    const fetchMock = vi.fn(() => {
      listCalls += 1;
      if (listCalls === 1) {
        return initial.promise;
      }
      if (listCalls === 2) {
        return page.promise;
      }
      return refresh.promise;
    });
    vi.stubGlobal('fetch', fetchMock);

    render(<Harness />);
    expect(screen.getByTestId('loading')).toHaveTextContent('true');

    await act(async () => {
      initial.resolve(
        reply({
          items: [occurrence({ occurrenceId: 'occ_initial', message: 'Initial' })],
          total: 1,
          offset: 0,
          runtimeUnavailable: false,
        }),
      );
      await Promise.resolve();
    });
    await waitFor(() =>
      expect(screen.getByTestId('items')).toHaveTextContent('Initial'),
    );

    await userEvent.click(screen.getByRole('button', { name: 'Next page' }));
    await userEvent.click(screen.getByRole('button', { name: 'Refresh' }));
    expect(listCalls).toBe(3);

    await act(async () => {
      refresh.resolve(
        reply({
          items: [occurrence({ occurrenceId: 'occ_new', message: 'Newest' })],
          total: 1,
          offset: 0,
          runtimeUnavailable: false,
        }),
      );
      await Promise.resolve();
    });
    await waitFor(() =>
      expect(screen.getByTestId('items')).toHaveTextContent('Newest'),
    );

    await act(async () => {
      page.resolve(
        reply({
          items: [occurrence({ occurrenceId: 'occ_stale', message: 'Stale' })],
          total: 1,
          offset: 50,
          runtimeUnavailable: false,
        }),
      );
      await Promise.resolve();
    });
    await waitFor(() =>
      expect(screen.getByTestId('items')).toHaveTextContent('Newest'),
    );
    expect(screen.getByTestId('offset')).toHaveTextContent('0');
    expect(screen.getByTestId('loading')).toHaveTextContent('false');
  });

  it('ignores stale detail responses and keeps the latest selection', async () => {
    const oldDetail = deferred<Response>();
    const newDetail = deferred<Response>();
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes('/api/diagnostics/occurrences?')) {
        return Promise.resolve(
          reply({
            items: [occurrence()],
            total: 1,
            offset: 0,
            runtimeUnavailable: false,
          }),
        );
      }
      if (url.endsWith('/old')) {
        return oldDetail.promise;
      }
      return newDetail.promise;
    });
    vi.stubGlobal('fetch', fetchMock);

    render(<Harness />);
    await waitFor(() =>
      expect(screen.getByTestId('items')).toHaveTextContent(
        'Provider unavailable.',
      ),
    );

    await userEvent.click(screen.getByRole('button', { name: 'Open old' }));
    await userEvent.click(screen.getByRole('button', { name: 'Open new' }));
    await act(async () => {
      newDetail.resolve(
        reply(occurrence({ occurrenceId: 'new', message: 'New detail' })),
      );
      await Promise.resolve();
    });
    await waitFor(() =>
      expect(screen.getByTestId('detail')).toHaveTextContent('New detail'),
    );

    await act(async () => {
      oldDetail.resolve(
        reply(occurrence({ occurrenceId: 'old', message: 'Old detail' })),
      );
      await Promise.resolve();
    });
    await waitFor(() =>
      expect(screen.getByTestId('detail')).toHaveTextContent('New detail'),
    );
    expect(screen.getByTestId('selected')).toHaveTextContent('new');
  });
});
