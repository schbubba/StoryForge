import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import type { DiagnosticOccurrence } from '../api/client';
import { reply } from '../test/reply';
import { DiagnosticOccurrencesPanel } from './DiagnosticOccurrencesPanel';

function occurrence(
  overrides: Partial<DiagnosticOccurrence> = {},
): DiagnosticOccurrence {
  return {
    occurrenceId: 'occ_host_a1b2c3d4',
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
    runId: 'run_1',
    stepId: 'draft',
    attempt: 2,
    projectId: 'project_1',
    workflowId: 'short-drama-episode',
    workflowVersion: '1.0.0',
    providerId: 'local-a',
    modelId: 'model-1',
    integrationId: null,
    connectionId: 'conn-1',
    retryable: true,
    fingerprint: 'v1:0123456789abcdef0123456789abcdef',
    fingerprintVersion: 'v1',
    details: { http_status: 503, attempt: 2 },
    exceptionType: 'ProviderUnavailableError',
    ...overrides,
  };
}

function page(
  items: DiagnosticOccurrence[],
  overrides: Partial<{
    total: number;
    limit: number;
    offset: number;
    runtimeUnavailable: boolean;
  }> = {},
) {
  return {
    items,
    total: overrides.total ?? items.length,
    limit: overrides.limit ?? 50,
    offset: overrides.offset ?? 0,
    runtimeUnavailable: overrides.runtimeUnavailable ?? false,
  };
}

function renderPanel() {
  return render(
    <MemoryRouter>
      <DiagnosticOccurrencesPanel />
    </MemoryRouter>,
  );
}

function listCalls(fetchMock: ReturnType<typeof vi.fn>) {
  return fetchMock.mock.calls
    .map(([input]) => String(input))
    .filter((url) => url.startsWith('/api/diagnostics/occurrences?'));
}

afterEach(() => vi.unstubAllGlobals());

describe('DiagnosticOccurrencesPanel', () => {
  it('loads occurrences, hides debug records, groups fingerprints and links to runs and steps', async () => {
    const first = occurrence();
    const second = occurrence({
      occurrenceId: 'occ_host_b2c3d4e5',
      timestamp: '2026-12-18T11:00:00Z',
      severity: 'warning',
    });
    const other = {
      ...occurrence({
        occurrenceId: 'occ_rt_c3d4e5f6',
        timestamp: '2026-12-18T12:00:00Z',
        severity: 'warning',
        code: 'provider.rate-limited',
        category: 'provider',
        sourceBoundary: 'provider.adapter',
        operation: 'provider.request',
        message: 'Provider rate limit.',
        fingerprint: 'v1:abcdef0123456789abcdef0123456789',
        runId: null,
        stepId: null,
        attempt: null,
        providerId: null,
        integrationId: 'example-integration',
        details: null,
      }),
      apiKey: 'fixture-top-level-secret',
    };
    const debug = occurrence({
      occurrenceId: 'occ_host_debug1234',
      severity: 'debug',
      code: 'debug.detail',
      message: 'Debug record must not appear.',
    });
    const fetchMock = vi.fn().mockResolvedValue(
      reply(page([first, second, other, debug], { total: 3 })),
    );
    vi.stubGlobal('fetch', fetchMock);

    renderPanel();

    const table = await screen.findByRole('region', {
      name: 'Diagnostic occurrences table',
    });
    expect(await within(table).findByText('Provider rate limit.')).toBeInTheDocument();
    expect(within(table).getAllByText('Provider unavailable.')).toHaveLength(2);
    expect(screen.queryByText('Debug record must not appear.')).not.toBeInTheDocument();
    expect(screen.queryByText(/fixture-top-level-secret/)).not.toBeInTheDocument();
    expect(screen.queryByText('debug.detail')).not.toBeInTheDocument();

    const initialUrl = new URL(listCalls(fetchMock)[0], 'http://host');
    expect(initialUrl.searchParams.get('limit')).toBe('50');
    expect(initialUrl.searchParams.get('offset')).toBe('0');
    expect(Number.isNaN(Date.parse(initialUrl.searchParams.get('since') ?? ''))).toBe(
      false,
    );

    const group = screen.getByText(/2 occurrences/).closest('details');
    expect(group).not.toBeNull();
    expect(group).not.toHaveAttribute('open');
    await userEvent.click(
      within(group as HTMLElement).getByText('Provider unavailable.'),
    );
    expect(group).toHaveAttribute('open');
    expect(
      within(group as HTMLElement).getAllByRole('link', { name: 'Run run_1' })[0],
    ).toHaveAttribute('href', '/runs/run_1');
    expect(
      within(group as HTMLElement).getAllByRole('link', { name: 'Step draft' })[0],
    ).toHaveAttribute('href', '/runs/run_1#step-draft-2');

    expect(
      within(table).getAllByRole('link', { name: 'Run run_1' })[0],
    ).toHaveAttribute('href', '/runs/run_1');
    expect(
      within(table).getAllByRole('link', { name: /Step draft attempt 2/ })[0],
    ).toHaveAttribute('href', '/runs/run_1#step-draft-2');
  });

  it('applies all documented filters and pages through results', async () => {
    const items = [occurrence(), occurrence({ occurrenceId: 'occ_host_b2c3d4e5' })];
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = new URL(String(input), 'http://host');
      const offset = Number(url.searchParams.get('offset') ?? 0);
      return Promise.resolve(reply(page(items, { total: 75, offset })));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPanel();
    await screen.findByRole('region', { name: 'Diagnostic occurrences table' });

    await userEvent.selectOptions(screen.getByLabelText('Time range'), '7d');
    await userEvent.selectOptions(screen.getByLabelText('Severity'), 'error');
    await userEvent.selectOptions(screen.getByLabelText('Category'), 'provider');
    await userEvent.selectOptions(
      screen.getByLabelText('Boundary'),
      'workflow.runtime',
    );
    await userEvent.type(screen.getByLabelText('Workflow'), 'short@1.0.0');
    await userEvent.type(screen.getByLabelText('Run ID'), 'run_1');
    await userEvent.type(screen.getByLabelText('Step ID'), 'draft');
    await userEvent.type(screen.getByLabelText('Provider'), 'local-a');
    await userEvent.type(screen.getByLabelText('Integration'), 'example');
    await userEvent.type(screen.getByLabelText('Fingerprint'), 'v1:abc');
    await userEvent.click(screen.getByRole('button', { name: 'Apply filters' }));

    await waitFor(() => expect(listCalls(fetchMock)).toHaveLength(2));
    const applied = new URL(listCalls(fetchMock)[1], 'http://host');
    expect(applied.searchParams.get('severity')).toBe('error');
    expect(applied.searchParams.get('category')).toBe('provider');
    expect(applied.searchParams.get('boundary')).toBe('workflow.runtime');
    expect(applied.searchParams.get('workflow')).toBe('short@1.0.0');
    expect(applied.searchParams.get('run')).toBe('run_1');
    expect(applied.searchParams.get('step')).toBe('draft');
    expect(applied.searchParams.get('provider')).toBe('local-a');
    expect(applied.searchParams.get('integration')).toBe('example');
    expect(applied.searchParams.get('fingerprint')).toBe('v1:abc');
    expect(applied.searchParams.get('offset')).toBe('0');
    expect(applied.searchParams.get('limit')).toBe('50');

    await waitFor(() =>
      expect(screen.getByRole('button', { name: 'Next page' })).toBeEnabled(),
    );
    await userEvent.click(screen.getByRole('button', { name: 'Next page' }));
    await waitFor(() => expect(listCalls(fetchMock)).toHaveLength(3));
    expect(
      new URL(listCalls(fetchMock)[2], 'http://host').searchParams.get('offset'),
    ).toBe('50');

    await waitFor(() =>
      expect(
        screen.getByRole('button', { name: 'Previous page' }),
      ).toBeEnabled(),
    );
    await userEvent.click(
      screen.getByRole('button', { name: 'Previous page' }),
    );
    await waitFor(() => expect(listCalls(fetchMock)).toHaveLength(4));
    expect(
      new URL(listCalls(fetchMock)[3], 'http://host').searchParams.get('offset'),
    ).toBe('0');
  });

  it('shows empty and runtime-unavailable states', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue(
        reply(page([], { runtimeUnavailable: true })),
      ),
    );

    renderPanel();

    expect(
      await screen.findByText('No errors or warnings match these filters.'),
    ).toBeInTheDocument();
    expect(screen.getByRole('status')).toHaveTextContent(
      'Runtime diagnostics are unavailable. Showing host records only.',
    );
  });

  it('shows an error with its request id and retries', async () => {
    let fail = true;
    const fetchMock = vi.fn(() => {
      if (fail) {
        return Promise.resolve(
          reply({ error: 'Occurrence query failed.' }, 500, {
            'X-Request-Id': 'req_occurrences',
          }),
        );
      }
      return Promise.resolve(reply(page([occurrence()])));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPanel();

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Occurrence query failed.');
    expect(alert).toHaveTextContent('req_occurrences');

    fail = false;
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(
      await screen.findByRole('region', { name: 'Diagnostic occurrences table' }),
    ).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledTimes(2);
  });

  it('shows allowlisted occurrence details and hides extra fields', async () => {
    const id = 'occ_host_a1b2c3d4';
    const detail = {
      ...occurrence({
        occurrenceId: id,
        details: {
          http_status: 503,
          setting: 'provider',
          retry_after_seconds: 30,
          apiKey: 'fixture-detail-secret',
          unsafe_path: 'C:/fixture-private-folder/data',
          nested: { value: 'fixture-nested-secret' },
        },
      }),
      apiKey: 'fixture-top-level-secret',
      exceptionStack: 'fixture-stack-trace',
    };
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url.startsWith('/api/diagnostics/occurrences?')) {
        return Promise.resolve(reply(page([occurrence({ occurrenceId: id })])));
      }
      if (url === `/api/diagnostics/occurrences/${id}`) {
        return Promise.resolve(reply(detail));
      }
      return Promise.reject(new Error(`Unexpected request: ${url}`));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPanel();
    await userEvent.click(
      await screen.findByRole('button', {
        name: `View details for ${id}`,
      }),
    );

    const heading = await screen.findByRole('heading', {
      name: 'Occurrence details',
    });
    expect(heading).toBeInTheDocument();
    const detailRegion = heading.closest('.diagnostic-detail') as HTMLElement;
    expect(await within(detailRegion).findByText('503')).toBeInTheDocument();
    expect(
      within(detailRegion).getAllByText('provider').length,
    ).toBeGreaterThanOrEqual(1);
    expect(within(detailRegion).getByText('30')).toBeInTheDocument();
    expect(within(detailRegion).getByText('trace-1')).toBeInTheDocument();
    expect(within(detailRegion).getByText('req-1')).toBeInTheDocument();
    expect(
      screen.queryByText(/fixture-detail-secret/),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByText(/fixture-top-level-secret/),
    ).not.toBeInTheDocument();
    expect(screen.queryByText(/fixture-private-folder/)).not.toBeInTheDocument();
    expect(screen.queryByText(/fixture-nested-secret/)).not.toBeInTheDocument();
    expect(screen.queryByText(/fixture-stack-trace/)).not.toBeInTheDocument();
    expect(screen.queryByText('apiKey')).not.toBeInTheDocument();
    expect(screen.queryByText('unsafe_path')).not.toBeInTheDocument();

    await userEvent.click(
      screen.getByRole('button', { name: 'Close details' }),
    );
    expect(
      screen.queryByRole('heading', { name: 'Occurrence details' }),
    ).not.toBeInTheDocument();
  });

  it('refuses a debug occurrence from the detail route', async () => {
    const id = 'occ_host_debug1234';
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url.startsWith('/api/diagnostics/occurrences?')) {
        return Promise.resolve(reply(page([occurrence({ occurrenceId: id })])));
      }
      return Promise.resolve(
        reply(
          occurrence({
            occurrenceId: id,
            severity: 'debug',
            code: 'debug.detail',
            message: 'Debug detail must not appear.',
          }),
        ),
      );
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPanel();
    await userEvent.click(
      await screen.findByRole('button', {
        name: `View details for ${id}`,
      }),
    );

    expect(
      await screen.findByRole('alert'),
    ).toHaveTextContent('Debug records are not shown in this view.');
    expect(screen.queryByText('Debug detail must not appear.')).not.toBeInTheDocument();
  });
});
