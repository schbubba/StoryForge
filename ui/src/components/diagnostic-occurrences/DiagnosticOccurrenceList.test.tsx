import { describe, expect, it, vi } from 'vitest';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import type { DiagnosticOccurrence } from '../../api/client';
import { DiagnosticOccurrenceList } from './DiagnosticOccurrenceList';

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
    providerId: null,
    modelId: null,
    integrationId: null,
    connectionId: null,
    retryable: true,
    fingerprint: 'v1:0123456789abcdef0123456789abcdef',
    fingerprintVersion: 'v1',
    details: null,
    exceptionType: null,
    ...overrides,
  };
}

function renderList(
  props: Partial<Parameters<typeof DiagnosticOccurrenceList>[0]> = {},
) {
  const defaults = {
    pageItems: [occurrence()],
    total: 1,
    offset: 0,
    loading: false,
    onOpenDetail: vi.fn(),
    onPrevious: vi.fn(),
    onNext: vi.fn(),
  };
  render(
    <MemoryRouter>
      <DiagnosticOccurrenceList {...defaults} {...props} />
    </MemoryRouter>,
  );
  return { ...defaults, ...props };
}

describe('DiagnosticOccurrenceList', () => {
  it('renders occurrence rows with run and step links and detail action', async () => {
    const onOpenDetail = vi.fn();
    renderList({ onOpenDetail });

    const table = screen.getByRole('region', {
      name: 'Diagnostic occurrences table',
    });
    expect(within(table).getByText('Provider unavailable.')).toBeInTheDocument();
    expect(
      within(table).getByRole('link', { name: 'Run run_1' }),
    ).toHaveAttribute('href', '/runs/run_1');
    expect(
      within(table).getByRole('link', { name: /Step draft attempt 2/ }),
    ).toHaveAttribute('href', '/runs/run_1#step-draft-2');

    await userEvent.click(
      screen.getByRole('button', {
        name: 'View details for occ_host_a1b2c3d4',
      }),
    );
    expect(onOpenDetail).toHaveBeenCalledWith('occ_host_a1b2c3d4');
  });

  it('renders pagination state and calls page actions', async () => {
    const onPrevious = vi.fn();
    const onNext = vi.fn();
    renderList({
      pageItems: [
        occurrence({ occurrenceId: 'occ_1' }),
        occurrence({ occurrenceId: 'occ_2' }),
      ],
      total: 75,
      offset: 50,
      onPrevious,
      onNext,
    });

    expect(screen.getByText('Showing 51–52 of 75')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Previous page' }));
    await userEvent.click(screen.getByRole('button', { name: 'Next page' }));
    expect(onPrevious).toHaveBeenCalledTimes(1);
    expect(onNext).toHaveBeenCalledTimes(1);
  });

  it('disables pagination actions at the edges and while loading', () => {
    renderList({ total: 1, offset: 0 });
    expect(screen.getByRole('button', { name: 'Previous page' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Next page' })).toBeDisabled();
  });

  it('shows the empty state for an empty page', () => {
    renderList({ pageItems: [], total: 0 });
    expect(
      screen.getByText('No errors or warnings match these filters.'),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('region', { name: 'Diagnostic occurrences table' }),
    ).not.toBeInTheDocument();
  });
});
