import { render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { MemoryRouter } from 'react-router-dom';
import { reply } from '../test/reply';
import {
  SessionPermissionsProvider,
  type SessionIdentity,
} from '../lib/sessionPermissions';
import { ApprovalsPage } from './ApprovalsPage';
import { OperationsTodayPage } from './OperationsTodayPage';
import { RelatedOperations } from './operations/shared';

afterEach(() => vi.unstubAllGlobals());

const identity: SessionIdentity = {
  mode: 'Local',
  actor: 'owner',
  scopes: ['read', 'admin'],
  userId: 'user_owner',
  principalType: 'human',
  activeOrganizationId: 'org_1',
  permissions: [
    'operations.read',
    'operations.write',
    'operations.work.write',
    'operations.work.assign',
    'operations.decision.review',
    'operations.definitions.read',
    'operations.definitions.manage',
    'approval.review',
  ],
};

const emptyToday = {
  asOf: '2026-12-23T10:00:00Z',
  timeZone: 'UTC',
  dayStart: '2026-12-23T00:00:00Z',
  dayEnd: '2026-12-24T00:00:00Z',
  dueToday: [],
  dueCommitments: [],
  waitingDecisions: [],
};

const emptyOverdue = {
  asOf: '2026-12-23T10:00:00Z',
  timeZone: 'UTC',
  workItems: [],
  commitments: [],
  decisions: [],
};

describe('Operations Phase 7 UI', () => {
  it('shows attention counts and filtered entry links on the operations home', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
        if (url === '/api/auth/me') {
          return Promise.resolve(reply(identity));
        }
        if (url === '/api/operations/today') {
          return Promise.resolve(reply(emptyToday));
        }
        if (url === '/api/operations/overdue') {
          return Promise.resolve(reply(emptyOverdue));
        }
        if (url === '/api/operations/views/at-risk') {
          return Promise.resolve(
            reply({ asOf: emptyToday.asOf, timeZone: 'UTC', items: [] }),
          );
        }
        if (url === '/api/operations/views/bottlenecks') {
          return Promise.resolve(
            reply({
              asOf: emptyToday.asOf,
              timeZone: 'UTC',
              upcomingWindowEnd: emptyToday.dayEnd,
              oldestOpenAgeSeconds: 0,
              oldestOpenCreatedAt: null,
              openWorkItems: 0,
              overdueWorkItems: 0,
              upcomingDueWorkItems: 0,
              overdueCommitments: 0,
              openDecisions: 0,
              queues: [],
            }),
          );
        }
        if (url.startsWith('/api/operations?')) {
          return Promise.resolve(reply({ items: [] }));
        }
        if (url === '/api/operations/parties') {
          return Promise.resolve(reply({ items: [] }));
        }
        if (url === '/api/operations/home') {
          return Promise.resolve(
            reply({
              asOf: emptyToday.asOf,
              timeZone: 'UTC',
              counts: {
                dueToday: 1,
                overdueWorkItems: 7,
                openWorkItems: 12,
                atRiskCommitments: 2,
                breachedCommitments: 3,
                waitingDecisions: 4,
                failedRuleRuns: 5,
                failedIntegrationActions: 6,
                reservationConflicts: 8,
                unclaimedQueueWork: 9,
                failedLinkedRuns: 10,
              },
            }),
          );
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      }),
    );

    render(
      <MemoryRouter>
        <OperationsTodayPage />
      </MemoryRouter>,
    );

    expect(await screen.findByRole('heading', { name: 'Attention now' })).toBeInTheDocument();
    expect(screen.getByRole('rowheader', { name: 'Overdue work' }).closest('tr')).toHaveTextContent('7');
    expect(screen.getByRole('rowheader', { name: 'Failed outbox actions' }).closest('tr')).toHaveTextContent('6');
    expect(screen.getByRole('rowheader', { name: 'Unclaimed queue work' }).closest('tr')).toHaveTextContent('9');
    expect(screen.getByRole('rowheader', { name: 'Failed linked runs' }).closest('tr')).toHaveTextContent('10');
    expect(screen.getByRole('link', { name: 'View overdue work' })).toHaveAttribute(
      'href',
      '/operations/work-items?view=overdue',
    );
    expect(screen.getByRole('link', { name: 'Reports & saved views' })).toHaveAttribute(
      'href',
      '/operations/reports',
    );
  });

  it('shows related operation links only when the API returns them and permission allows', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      if (String(input) === '/api/operations/related?targetType=run&targetId=run_1') {
        return Promise.resolve(
          reply({
            items: [
              {
                operationId: 'op_1',
                title: 'Client intake',
                state: 'active',
                relation: 'evidence_for',
                linkId: 'link_1',
              },
            ],
          }),
        );
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    const { unmount } = render(
      <MemoryRouter>
        <SessionPermissionsProvider identity={identity}>
          <RelatedOperations targetType="run" targetId="run_1" />
        </SessionPermissionsProvider>
      </MemoryRouter>,
    );

    expect(await screen.findByRole('heading', { name: 'Related operations' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Client intake' })).toHaveAttribute(
      'href',
      '/operations/op_1',
    );
    unmount();
    fetchMock.mockClear();

    render(
      <MemoryRouter>
        <SessionPermissionsProvider
          identity={{ ...identity, permissions: ['project.read'] }}
        >
          <RelatedOperations targetType="run" targetId="run_1" />
        </SessionPermissionsProvider>
      </MemoryRouter>,
    );

    expect(screen.queryByRole('heading', { name: 'Related operations' })).not.toBeInTheDocument();
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it('shows workflow approvals and standalone decisions in one inbox with separate controls', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
        if (url === '/api/auth/me') {
          return Promise.resolve(reply(identity));
        }
        if (url === '/api/projects?includeArchived=true&limit=200') {
          return Promise.resolve(
            reply([{ projectId: 'project_1', name: 'Project One', status: 'active' }]),
          );
        }
        if (url === '/api/projects/project_1/approvals') {
          return Promise.resolve(
            reply([
              {
                runId: 'run_w',
                stepId: 'review',
                attempt: 1,
                ageSeconds: 10,
                requestedAt: '2026-12-23T09:00:00Z',
              },
            ]),
          );
        }
        if (url === '/api/runs/run_w') {
          return Promise.resolve(
            reply({
              runId: 'run_w',
              workflowId: 'review-flow',
              workflowVersion: '1.0.0',
              status: 'waiting_for_approval',
              error: null,
              createdAt: '2026-12-23T09:00:00Z',
              updatedAt: '2026-12-23T09:00:00Z',
              steps: [],
              approvals: [],
              pendingStepId: 'review',
              pendingPrompt: 'Approve the workflow draft?',
            }),
          );
        }
        if (url === '/api/operations/decisions?status=open&limit=100') {
          return Promise.resolve(
            reply({
              items: [
                {
                  decision: {
                    decisionId: 'dec_1',
                    organizationId: 'org_1',
                    workItemId: 'wi_1',
                    prompt: 'Approve the standalone exception?',
                    status: 'open',
                    createdAt: '2026-12-23T09:00:00Z',
                    updatedAt: '2026-12-23T09:00:00Z',
                  },
                  workItemTitle: 'Exception item',
                  workItemStatus: 'waiting_for_decision',
                },
              ],
            }),
          );
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      }),
    );

    render(
      <MemoryRouter initialEntries={['/approvals']}>
        <ApprovalsPage />
      </MemoryRouter>,
    );

    expect(await screen.findByRole('heading', { name: 'Workflow approvals' })).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Standalone operations decisions' })).toBeInTheDocument();
    expect(
      await screen.findByRole('button', { name: /Approve the workflow draft\?/ }),
    ).toBeInTheDocument();
    expect(await screen.findByText('Approve the standalone exception?')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Exception item' })).toHaveAttribute(
      'href',
      '/operations/work-items/wi_1',
    );
    expect(screen.getByRole('button', { name: 'Record decision' })).toBeInTheDocument();
    expect(screen.getByText(/Workflow approvals come from waiting runs/)).toBeInTheDocument();
  });
});
