import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import type { DiagnosticOccurrence } from '../../api/client';
import { DiagnosticDetailPane } from './DiagnosticDetailPane';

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
    details: {
      http_status: 503,
      apiKey: 'fixture-detail-secret',
      nested: { value: 'fixture-nested-secret' },
    },
    exceptionType: 'ProviderUnavailableError',
    ...overrides,
  };
}

function renderPane(
  props: Partial<Parameters<typeof DiagnosticDetailPane>[0]> = {},
) {
  const defaults = {
    detail: occurrence(),
    loading: false,
    error: null,
    onClose: vi.fn(),
  };
  render(
    <MemoryRouter>
      <DiagnosticDetailPane {...defaults} {...props} />
    </MemoryRouter>,
  );
  return { ...defaults, ...props };
}

afterEach(() => {
  vi.restoreAllMocks();
});

describe('DiagnosticDetailPane', () => {
  it('renders allowlisted details, links and closes', async () => {
    const { onClose } = renderPane();

    expect(
      screen.getByRole('heading', { name: 'Occurrence details' }),
    ).toBeInTheDocument();
    expect(screen.getByText('503')).toBeInTheDocument();
    expect(screen.getByText('trace-1')).toBeInTheDocument();
    expect(screen.getByText('req-1')).toBeInTheDocument();
    expect(
      screen.getByRole('link', { name: 'run_1' }),
    ).toHaveAttribute('href', '/runs/run_1');
    expect(
      screen.getByRole('link', { name: 'draft' }),
    ).toHaveAttribute('href', '/runs/run_1#step-draft-2');
    expect(screen.getByText('short-drama-episode@1.0.0')).toBeInTheDocument();
    expect(screen.queryByText(/fixture-detail-secret/)).not.toBeInTheDocument();
    expect(screen.queryByText('apiKey')).not.toBeInTheDocument();
    expect(screen.queryByText(/fixture-nested-secret/)).not.toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Close details' }));
    expect(onClose).toHaveBeenCalledTimes(1);
  });

  it('shows loading and error states', () => {
    const { rerender } = render(
      <MemoryRouter>
        <DiagnosticDetailPane
          detail={null}
          loading
          error={null}
          onClose={vi.fn()}
        />
      </MemoryRouter>,
    );
    expect(screen.getByText('Loading occurrence…')).toBeInTheDocument();
    expect(screen.getByText('Loading occurrence…')).toHaveAttribute(
      'role',
      'status',
    );

    rerender(
      <MemoryRouter>
        <DiagnosticDetailPane
          detail={null}
          loading={false}
          error={{ message: 'Detail route failed.', requestId: 'req_detail' }}
          onClose={vi.fn()}
        />
      </MemoryRouter>,
    );
    const alert = screen.getByRole('alert');
    expect(within(alert).getByText('Detail route failed.')).toBeInTheDocument();
    expect(alert).toHaveTextContent('req_detail');
  });
});
