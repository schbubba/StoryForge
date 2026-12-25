import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { MemoryRouter } from 'react-router-dom';
import { reply } from '../test/reply';
import { OperationsReportsPage } from './OperationsReportsPage';

afterEach(() => vi.unstubAllGlobals());

const identity = {
  mode: 'Local',
  actor: 'owner',
  scopes: ['read', 'admin'],
  kind: 'owner',
  userId: 'user_owner',
  displayName: 'Owner',
  principalType: 'human',
  activeOrganizationId: 'org_1',
  permissions: ['operations.read', 'reporting.read'],
};

const report = {
  asOf: '2026-12-23T10:00:00Z',
  timeZone: 'UTC',
  counts: {
    dueToday: 2,
    overdueWorkItems: 3,
    openWorkItems: 8,
    atRiskCommitments: 1,
    breachedCommitments: 4,
    waitingDecisions: 5,
    failedRuleRuns: 6,
    failedIntegrationActions: 7,
    reservationConflicts: 9,
    unclaimedQueueWork: 10,
    failedLinkedRuns: 11,
  },
  aging: [{ bucket: '0-1d', openWorkItems: 4, overdueWorkItems: 2 }],
  byQueue: [
    {
      queueId: 'q_1',
      name: 'Intake queue',
      openWorkItems: 5,
      overdueWorkItems: 1,
      waitingDecisions: 2,
    },
  ],
};

const savedView = (overrides: Record<string, unknown> = {}) => ({
  viewId: 'view_1',
  organizationId: 'org_1',
  ownerUserId: 'user_owner',
  name: 'My overdue work',
  viewType: 'work_items',
  filters: { status: 'open' },
  display: {},
  shared: true,
  version: 1,
  createdAt: '2026-12-23T09:00:00Z',
  updatedAt: '2026-12-23T09:00:00Z',
  ...overrides,
});

describe('OperationsReportsPage', () => {
  it('denies access and skips operations requests without operations.read', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      if (String(input) === '/api/auth/me') {
        return Promise.resolve(
          reply({ ...identity, permissions: ['project.read'] }),
        );
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter>
        <OperationsReportsPage />
      </MemoryRouter>,
    );

    expect(await screen.findByText('Permission required')).toBeInTheDocument();
    expect(
      screen.getByText(
        'Viewing operations reports needs the operations.read permission.',
      ),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('link', { name: 'Open document reports' }),
    ).not.toBeInTheDocument();
    expect(
      fetchMock.mock.calls.some(([input]) =>
        String(input).startsWith('/api/operations'),
      ),
    ).toBe(false);
  });

  it('shows accessible summary tables, saved views, creates and deletes a view, and exports JSON', async () => {
    const calls: Array<{ url: string; method: string; init?: RequestInit }> = [];
    const views = [savedView()];
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      calls.push({ url, method, init });
      if (url === '/api/auth/me') {
        return Promise.resolve(reply(identity));
      }
      if (url === '/api/operations/reports/summary') {
        return Promise.resolve(reply(report));
      }
      if (url === '/api/operations/saved-views' && method === 'GET') {
        return Promise.resolve(reply({ items: views }));
      }
      if (url === '/api/operations/saved-views' && method === 'POST') {
        return Promise.resolve(reply(savedView({ viewId: 'view_2', name: 'New view' }), 201));
      }
      if (url === '/api/operations/saved-views/view_1' && method === 'GET') {
        return Promise.resolve(reply(savedView(), 200, { ETag: '"v1"' }));
      }
      if (url === '/api/operations/saved-views/view_1' && method === 'DELETE') {
        return Promise.resolve(reply(null, 204, { ETag: '"v2"' }));
      }
      if (url === '/api/operations/export?dataset=operations&format=json&limit=1000') {
        return Promise.resolve(
          reply({
            dataset: 'operations',
            format: 'json',
            asOf: '2026-12-23T10:00:00Z',
            limit: 1000,
            truncated: false,
            columns: ['operationId', 'title'],
            rows: [{ operationId: 'op_1', title: 'Client intake' }],
          }),
        );
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter>
        <OperationsReportsPage />
      </MemoryRouter>,
    );

    expect(await screen.findByRole('heading', { name: 'Summary report' })).toBeInTheDocument();
    expect(
      screen.getByRole('link', { name: 'Open document reports' }),
    ).toHaveAttribute('href', '/reporting');
    expect(screen.getByText(/as of/)).toBeInTheDocument();
    expect(screen.getByRole('table', { name: 'Current operations counts' })).toBeInTheDocument();
    expect(screen.getByRole('rowheader', { name: 'Reservation conflicts' }).closest('tr')).toHaveTextContent('9');
    expect(screen.getByRole('table', { name: 'Open and overdue work by age' })).toBeInTheDocument();
    expect(screen.getByRole('table', { name: 'Open and overdue work by queue' })).toBeInTheDocument();
    expect(screen.getByText('My overdue work')).toBeInTheDocument();

    await userEvent.type(screen.getByLabelText('Name'), 'New view');
    await userEvent.selectOptions(screen.getByLabelText('View type'), 'overdue');
    await userEvent.click(screen.getByRole('checkbox', { name: /Share with this organization/ }));
    await userEvent.click(screen.getByRole('button', { name: 'Save view' }));
    await waitFor(() =>
      expect(calls.some((call) => call.url === '/api/operations/saved-views' && call.method === 'POST')).toBe(true),
    );
    const createCall = calls.find((call) => call.url === '/api/operations/saved-views' && call.method === 'POST');
    expect(createCall?.init?.headers).toMatchObject({
      'Idempotency-Key': expect.stringContaining('saved-view'),
    });
    expect(JSON.parse(String(createCall?.init?.body))).toMatchObject({
      name: 'New view',
      viewType: 'overdue',
      shared: true,
    });

    await userEvent.click(screen.getByRole('button', { name: 'Delete My overdue work' }));
    await waitFor(() =>
      expect(calls.some((call) => call.url === '/api/operations/saved-views/view_1' && call.method === 'DELETE')).toBe(true),
    );
    const deleteCall = calls.find((call) => call.url === '/api/operations/saved-views/view_1' && call.method === 'DELETE');
    expect(deleteCall?.init?.headers).toMatchObject({
      'Idempotency-Key': expect.stringContaining('saved-view-delete'),
      'If-Match': '"v1"',
    });

    await userEvent.click(screen.getByRole('button', { name: 'Export' }));
    expect(await screen.findByText(/Export ready: operations \(JSON\), 1 row\./)).toBeInTheDocument();
    expect(screen.getByLabelText('Export preview')).toHaveTextContent('Client intake');
  });

  it('shows empty saved views and reports export errors cleanly', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/me') {
        return Promise.resolve(reply(identity));
      }
      if (url === '/api/operations/reports/summary') {
        return Promise.resolve(reply(report));
      }
      if (url === '/api/operations/saved-views') {
        return Promise.resolve(reply({ items: [] }));
      }
      if (url.startsWith('/api/operations/export')) {
        return Promise.resolve(reply({ error: 'Export range is too large.' }, 400));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter>
        <OperationsReportsPage />
      </MemoryRouter>,
    );

    expect(await screen.findByText('No saved views yet.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Export' }));
    expect(await screen.findByText('Export error')).toBeInTheDocument();
    expect(screen.getByText('Export range is too large.')).toBeInTheDocument();
  });
});
