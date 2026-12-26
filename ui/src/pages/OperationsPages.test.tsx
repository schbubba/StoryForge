import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import type { Queue, WorkItem } from '../api/operationsApi';
import { reply } from '../test/reply';
import {
  adminIdentity,
  emptyAtRisk,
  emptyBottlenecks,
  emptyOverdue,
  emptyToday,
  jsonBody,
} from '../test/operationsPagesTestFixtures';
import { OperationDetailPage } from './OperationDetailPage';
import { OperationsCalendarsPage } from './OperationsCalendarsPage';
import { OperationsResourcesPage } from './OperationsResourcesPage';
import { OperationsTodayPage } from './OperationsTodayPage';
import { QueueDetailPage } from './QueueDetailPage';
import { QueuesPage } from './QueuesPage';
import { WorkItemDetailPage } from './WorkItemDetailPage';

const readOnlyIdentity = {
  ...adminIdentity,
  scopes: ['read'],
  permissions: ['operations.read'],
};

function renderWorkItemEvidencePage() {
  return render(
    <MemoryRouter initialEntries={['/operations/work-items/wi_evidence']}>
      <Routes>
        <Route
          path="/operations/work-items/:workItemId"
          element={<WorkItemDetailPage />}
        />
      </Routes>
    </MemoryRouter>,
  );
}

function stubWorkItemEvidenceFetch(readyForCompletion: boolean) {
  let completed = false;
  const baseItem: WorkItem = {
    workItemId: 'wi_evidence',
    organizationId: 'org_1',
    operationId: 'op_evidence',
    queueId: null,
    kind: 'task',
    title: 'SOW evidence item',
    description: null,
    status: 'in_progress',
    priority: 'normal',
    assigneeType: 'person',
    assigneeId: 'user_owner',
    dueAt: null,
    completionCriteria: ['linked_run_succeeded', 'artifact_evidence'],
    readyForCompletion,
    completionBlockers: readyForCompletion
      ? []
      : [
          'A linked successful run is required to complete this work item.',
          'A linked artifact reference is required to complete this work item.',
        ],
    version: 1,
    createdAt: '2026-12-22T09:00:00Z',
    updatedAt: '2026-12-22T09:00:00Z',
  };
  vi.stubGlobal(
    'fetch',
    vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = (init?.method ?? 'GET').toUpperCase();
      if (url === '/api/auth/me') {
        return Promise.resolve(reply(adminIdentity));
      }
      if (url === '/api/operations/work-items/wi_evidence' && method === 'GET') {
        return Promise.resolve(
          reply(
            completed
              ? {
                  ...baseItem,
                  status: 'done',
                  readyForCompletion: true,
                  completionBlockers: [],
                  version: 2,
                  completedAt: '2026-12-22T09:20:00Z',
                }
              : baseItem,
          ),
        );
      }
      if (url === '/api/operations/work-items/wi_evidence/complete') {
        completed = true;
        return Promise.resolve(
          reply({ ...baseItem, status: 'done', version: 2 }),
        );
      }
      if (url === '/api/operations/work-items/wi_evidence/decisions') {
        return Promise.resolve(reply({ items: [] }));
      }
      if (
        url === '/api/operations/queues?limit=100' ||
        url === '/api/operations/teams?limit=100'
      ) {
        return Promise.resolve(reply({ items: [] }));
      }
      if (url === '/api/operations/work-items/wi_evidence/runs') {
        return Promise.resolve(
          reply({
            items: [
              {
                linkId: 'lnk_waiting',
                operationId: 'op_evidence',
                sourceType: 'work_item',
                sourceId: 'wi_evidence',
                runId: 'run_waiting',
                relation: 'assigned_run',
                projectId: 'project_1',
                status: 'waiting_for_approval',
                waitingStepId: 'approval',
                lastSequence: 3,
                observedAt: '2026-12-22T09:10:00Z',
                observed: true,
              },
              {
                linkId: 'lnk_failed',
                operationId: 'op_evidence',
                sourceType: 'work_item',
                sourceId: 'wi_evidence',
                runId: 'run_failed',
                relation: 'assigned_run',
                projectId: 'project_1',
                status: 'failed',
                waitingStepId: null,
                lastSequence: 4,
                observedAt: '2026-12-22T09:11:00Z',
                observed: true,
              },
            ],
            requests: [
              {
                outboxId: 'out_1',
                organizationId: 'org_1',
                sourceType: 'work_item',
                sourceId: 'wi_evidence',
                operationId: 'op_evidence',
                workItemId: 'wi_evidence',
                projectId: 'project_1',
                workflowId: 'statement-of-work',
                workflowVersion: '1.0.0',
                requestKey: 'req-sow',
                status: 'dispatched',
                attempts: 1,
                nextAttemptAt: '2026-12-22T09:00:00Z',
                lastError: null,
                runId: 'run_waiting',
                createdAt: '2026-12-22T09:00:00Z',
                updatedAt: '2026-12-22T09:01:00Z',
                dispatchedAt: '2026-12-22T09:01:00Z',
                reused: false,
              },
            ],
            asOf: '2026-12-22T09:15:00Z',
          }),
        );
      }
      if (url === '/api/operations/work-items/wi_evidence/evidence') {
        return Promise.resolve(
          reply({
            items: [
              {
                linkId: 'lnk_art',
                operationId: 'op_evidence',
                sourceType: 'work_item',
                sourceId: 'wi_evidence',
                relation: 'evidence',
                artifactId: 'statement-of-work:draft',
                version: 1,
                status: 'available',
                projectId: 'project_1',
                artifactType: 'text',
                mediaType: 'application/json',
                byteLength: 42,
                runId: 'run_waiting',
                stepId: 'draft',
                createdAt: '2026-12-22T09:10:00Z',
                contentUrl:
                  '/api/artifacts/statement-of-work%3Adraft/versions/1/content?projectId=project_1',
              },
              {
                linkId: 'lnk_missing',
                operationId: 'op_evidence',
                sourceType: 'work_item',
                sourceId: 'wi_evidence',
                relation: 'evidence',
                artifactId: 'statement-of-work:missing',
                version: 2,
                status: 'unavailable',
                projectId: null,
                artifactType: null,
                mediaType: null,
                byteLength: null,
                runId: null,
                stepId: null,
                createdAt: null,
                contentUrl: null,
              },
            ],
            asOf: '2026-12-22T09:15:00Z',
          }),
        );
      }
      if (url === '/api/operations/work-items/wi_evidence/timeline') {
        return Promise.resolve(
          reply({
            items: [
              {
                sequence: 1,
                timelineId: 'tl_run',
                operationId: 'op_evidence',
                entityType: 'work_item',
                entityId: 'wi_evidence',
                eventType: 'run.waiting_for_approval',
                actorType: 'service',
                actorId: 'run-observer',
                correlationId: 'req-sow',
                summaryCode: 'run.waiting_for_approval',
                metadata: {
                  status: 'waiting_for_approval',
                  waitingStepId: 'approval',
                },
                links: [
                  { type: 'run', id: 'run_waiting', relation: 'assigned_run' },
                ],
                occurredAt: '2026-12-22T09:10:00Z',
              },
            ],
          }),
        );
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    }),
  );
  return { isCompleted: () => completed };
}

function stubCalendarsFetch() {
  const calendars: Array<Record<string, unknown>> = [];
  let timeZone = 'UTC';
  let calendarPosts: Array<Record<string, unknown>> = [];
  vi.stubGlobal(
    'fetch',
    vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = (init?.method ?? 'GET').toUpperCase();
      if (url === '/api/auth/me') {
        return Promise.resolve(
          reply({
            ...adminIdentity,
            permissions: [
              ...adminIdentity.permissions,
              'operations.resources.manage',
              'operations.rules.manage',
            ],
          }),
        );
      }
      if (url === '/api/operations/organization-time-zone') {
        if (method === 'PUT') {
          const body = jsonBody(init);
          timeZone = String(body.timeZone ?? 'UTC');
          return Promise.resolve(
            reply(
              {
                organizationId: 'org_1',
                timeZone,
                updatedAt: '2026-12-22T10:00:00Z',
                updatedByUserId: 'user_owner',
              },
              200,
              { ETag: '"tz"' },
            ),
          );
        }
        return Promise.resolve(
          reply({
            organizationId: 'org_1',
            timeZone,
            updatedAt: null,
            updatedByUserId: null,
          }),
        );
      }
      if (url === '/api/operations/calendars') {
        if (method === 'POST') {
          const body = jsonBody(init);
          calendarPosts = [body];
          const created = {
            calendarId: 'cal_created',
            organizationId: 'org_1',
            name: body.name,
            description: body.description,
            timeZone: body.timeZone,
            weeklyWindows: body.weeklyWindows,
            dateOverrides: body.dateOverrides,
            datedExceptions: body.datedExceptions,
            closures: body.closures,
            version: 1,
            createdAt: '2026-12-22T10:00:00Z',
            updatedAt: '2026-12-22T10:00:00Z',
          };
          calendars.push(created);
          return Promise.resolve(reply(created, 201, { ETag: '"cal"' }));
        }
        return Promise.resolve(reply({ items: calendars }));
      }
      if (url === '/api/operations/risk-policy') {
        return Promise.resolve(
          reply({
            defaultPolicy: {
              organizationId: 'org_1',
              operationTypeKey: null,
              atRiskLeadSeconds: 3600,
              requireIncompleteWork: false,
              updatedAt: '2026-12-22T09:00:00Z',
            },
            operationTypePolicies: [],
          }),
        );
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    }),
  );
  return {
    getTimeZone: () => timeZone,
    getCalendarPosts: () => calendarPosts,
  };
}

function renderCalendarsPage() {
  return render(
    <MemoryRouter>
      <OperationsCalendarsPage />
    </MemoryRouter>,
  );
}

afterEach(() => vi.unstubAllGlobals());

describe('Operations pages', () => {
  it('shows loading, an error with retry, and empty states on the today page', async () => {
    let todayCalls = 0;
    let resolveFirstToday: ((response: Response) => void) | null = null;
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/me') {
        return Promise.resolve(reply(adminIdentity));
      }
      if (url === '/api/operations/today') {
        todayCalls += 1;
        if (todayCalls === 1) {
          return new Promise<Response>((resolve) => {
            resolveFirstToday = resolve;
          });
        }
        return Promise.resolve(reply(emptyToday));
      }
      if (url === '/api/operations/overdue') {
        return Promise.resolve(reply(emptyOverdue));
      }
      if (url === '/api/operations/views/at-risk') {
        return Promise.resolve(reply(emptyAtRisk));
      }
      if (url === '/api/operations/views/bottlenecks') {
        return Promise.resolve(reply(emptyBottlenecks));
      }
      if (url === '/api/operations/parties') {
        return Promise.resolve(reply({ items: [] }));
      }
      if (url.startsWith('/api/operations?')) {
        return Promise.resolve(reply({ items: [] }));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter>
        <OperationsTodayPage />
      </MemoryRouter>,
    );
    expect(
      await screen.findByText("Loading today's operations…"),
    ).toBeInTheDocument();
    expect(resolveFirstToday).not.toBeNull();
    resolveFirstToday!(reply({ error: 'Operations unavailable' }, 503));

    expect(await screen.findByText('Could not load operations')).toBeInTheDocument();
    expect(screen.getByText('Operations unavailable')).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('Nothing is due today.')).toBeInTheDocument();
    expect(screen.getByText('Nothing is overdue.')).toBeInTheDocument();
    expect(
      screen.getByText('No operations yet. Create one below.'),
    ).toBeInTheDocument();
    expect(todayCalls).toBe(2);
  });

  it('shows a permission state and skips operations requests when denied', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      if (String(input) === '/api/auth/me') {
        return Promise.resolve(
          reply({
            ...adminIdentity,
            permissions: ['project.read'],
          }),
        );
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter>
        <OperationsTodayPage />
      </MemoryRouter>,
    );
    expect(await screen.findByText('Permission required')).toBeInTheDocument();
    expect(
      screen.getByText('Viewing operations needs the operations.read permission.'),
    ).toBeInTheDocument();
    expect(
      fetchMock.mock.calls.some(([input]) =>
        String(input).startsWith('/api/operations'),
      ),
    ).toBe(false);
  });

  it('hides write controls when the session can only read', async () => {
    const item: WorkItem = {
      workItemId: 'wi_1',
      organizationId: 'org_1',
      operationId: 'op_1',
      queueId: null,
      kind: 'task',
      title: 'Read only item',
      description: null,
      status: 'open',
      priority: 'normal',
      assigneeType: null,
      assigneeId: null,
      dueAt: null,
      readyForCompletion: true,
      completionBlockers: [],
      version: 1,
      createdAt: '2026-12-22T09:00:00Z',
      updatedAt: '2026-12-22T09:00:00Z',
    };
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
        if (url === '/api/auth/me') {
          return Promise.resolve(reply(readOnlyIdentity));
        }
        if (url === '/api/operations/work-items/wi_1') {
          return Promise.resolve(reply(item));
        }
        if (url === '/api/operations/work-items/wi_1/decisions') {
          return Promise.resolve(reply({ items: [] }));
        }
        if (url === '/api/operations/work-items/wi_1/runs') {
          return Promise.resolve(reply({ items: [], requests: [], asOf: '2026-12-22T09:00:00Z' }));
        }
        if (url === '/api/operations/work-items/wi_1/evidence') {
          return Promise.resolve(reply({ items: [], asOf: '2026-12-22T09:00:00Z' }));
        }
        if (url === '/api/operations/work-items/wi_1/timeline') {
          return Promise.resolve(reply({ items: [] }));
        }
        if (url === '/api/operations/queues?limit=100') {
          return Promise.resolve(reply({ items: [] }));
        }
        if (url === '/api/operations/teams?limit=100') {
          return Promise.resolve(reply({ items: [] }));
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      }),
    );

    render(
      <MemoryRouter initialEntries={['/operations/work-items/wi_1']}>
        <Routes>
          <Route
            path="/operations/work-items/:workItemId"
            element={<WorkItemDetailPage />}
          />
        </Routes>
      </MemoryRouter>,
    );

    expect(
      await screen.findByRole('heading', { name: 'Read only item' }),
    ).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Assign' })).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Transition' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Request decision' }),
    ).not.toBeInTheDocument();
    expect(
      screen.getByText(
        'Requesting or recording decisions needs the operations.decision.review permission.',
      ),
    ).toBeInTheDocument();
  });

  it('hides queue creation from read-only sessions and lists queue work', async () => {
    const queue: Queue = {
      queueId: 'q_1',
      organizationId: 'org_1',
      name: 'Intake queue',
      description: 'Client intake',
      status: 'active',
      memberUserIds: [],
      createdAt: '2026-12-22T09:00:00Z',
      updatedAt: '2026-12-22T09:00:00Z',
    };
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
        if (url === '/api/auth/me') {
          return Promise.resolve(reply(readOnlyIdentity));
        }
        if (url === '/api/operations/queues?limit=100') {
          return Promise.resolve(reply({ items: [queue] }));
        }
        if (url === '/api/operations/queues/q_1') {
          return Promise.resolve(reply(queue));
        }
        if (url.startsWith('/api/operations/work-items?')) {
          return Promise.resolve(reply({ items: [] }));
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      }),
    );

    const { unmount } = render(
      <MemoryRouter initialEntries={['/operations/queues']}>
        <Routes>
          <Route path="/operations/queues" element={<QueuesPage />} />
          <Route
            path="/operations/queues/:queueId"
            element={<QueueDetailPage />}
          />
        </Routes>
      </MemoryRouter>,
    );

    expect(await screen.findByText('Intake queue')).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Create queue' }),
    ).not.toBeInTheDocument();
    unmount();

    render(
      <MemoryRouter initialEntries={['/operations/queues/q_1']}>
        <Routes>
          <Route
            path="/operations/queues/:queueId"
            element={<QueueDetailPage />}
          />
        </Routes>
      </MemoryRouter>,
    );
    expect(
      await screen.findByText('No work items are in this queue.'),
    ).toBeInTheDocument();
  });

  it('shows linked run waiting and failed states, artifact evidence, and blockers on a work item', async () => {
    const tracking = stubWorkItemEvidenceFetch(false);
    renderWorkItemEvidencePage();

    expect(
      await screen.findByRole('heading', { name: 'SOW evidence item' }),
    ).toBeInTheDocument();
    expect(await screen.findByText('waiting_for_approval')).toBeInTheDocument();
    expect(
      screen.getByText(/Waiting at step approval in the existing run approval inbox/),
    ).toBeInTheDocument();
    expect(screen.getByText(/The run failed\./)).toBeInTheDocument();
    expect(screen.getByText('statement-of-work:draft@1')).toBeInTheDocument();
    expect(
      screen.getByText(
        (_content, element) =>
          element?.tagName === 'P' &&
          (element.textContent?.includes('statement-of-work:missing@2') ?? false),
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByText(/A linked successful run is required/),
    ).toBeInTheDocument();
    expect(screen.getByText(/correlation req-sow/)).toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: 'Complete work item' }),
    ).toBeDisabled();
    expect(tracking.isCompleted()).toBe(false);
  });

  it('completes a ready work item from the detail page', async () => {
    const tracking = stubWorkItemEvidenceFetch(true);
    renderWorkItemEvidencePage();

    const readyButton = await screen.findByRole('button', {
      name: 'Complete work item',
    });
    expect(readyButton).toBeEnabled();
    await userEvent.click(readyButton);
    await waitFor(() => expect(tracking.isCompleted()).toBe(true));
  });

  it('shows operation linked runs, waiting and failed states, and artifact evidence', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
        if (url === '/api/auth/me') {
          return Promise.resolve(reply(adminIdentity));
        }
        if (url === '/api/operations/op_evidence') {
          return Promise.resolve(
            reply({
              operationId: 'op_evidence',
              organizationId: 'org_1',
              operationTypeKey: 'engagement',
              operationTypeVersion: 1,
              title: 'Engagement evidence',
              description: null,
              state: 'open',
              priority: 'normal',
              coordinatorUserId: null,
              partyId: null,
              fields: {},
              outcomeCode: null,
              cancellationReasonCode: null,
              createdAt: '2026-12-22T09:00:00Z',
              updatedAt: '2026-12-22T09:00:00Z',
            }),
          );
        }
        if (url === '/api/operations/op_evidence/records?limit=100') {
          return Promise.resolve(reply({ items: [] }));
        }
        if (url === '/api/operations/op_evidence/links') {
          return Promise.resolve(reply({ items: [] }));
        }
        if (url === '/api/operations/op_evidence/timeline?limit=50') {
          return Promise.resolve(reply({ items: [], nextCursor: null }));
        }
        if (url === '/api/operations/record-types?state=published') {
          return Promise.resolve(reply({ items: [] }));
        }
        if (url === '/api/operations/op_evidence/runs') {
          return Promise.resolve(
            reply({
              items: [
                {
                  linkId: 'lnk_op_run',
                  operationId: 'op_evidence',
                  sourceType: 'operation',
                  sourceId: 'op_evidence',
                  runId: 'run_operation_waiting',
                  relation: 'assigned_run',
                  projectId: 'project_1',
                  status: 'waiting_for_approval',
                  waitingStepId: 'approval',
                  lastSequence: 2,
                  observedAt: '2026-12-22T09:10:00Z',
                  observed: true,
                },
                {
                  linkId: 'lnk_op_failed',
                  operationId: 'op_evidence',
                  sourceType: 'operation',
                  sourceId: 'op_evidence',
                  runId: 'run_operation_failed',
                  relation: 'assigned_run',
                  projectId: 'project_1',
                  status: 'failed',
                  waitingStepId: null,
                  lastSequence: 3,
                  observedAt: '2026-12-22T09:11:00Z',
                  observed: true,
                },
              ],
              requests: [],
              asOf: '2026-12-22T09:15:00Z',
            }),
          );
        }
        if (url === '/api/operations/op_evidence/evidence') {
          return Promise.resolve(
            reply({
              items: [
                {
                  linkId: 'lnk_op_art',
                  operationId: 'op_evidence',
                  sourceType: 'operation',
                  sourceId: 'op_evidence',
                  relation: 'evidence',
                  artifactId: 'statement-of-work:draft',
                  version: 1,
                  status: 'available',
                  projectId: 'project_1',
                  artifactType: 'text',
                  mediaType: 'application/json',
                  byteLength: 42,
                  runId: 'run_operation_waiting',
                  stepId: 'draft',
                  createdAt: '2026-12-22T09:10:00Z',
                  contentUrl:
                    '/api/artifacts/statement-of-work%3Adraft/versions/1/content?projectId=project_1',
                },
              ],
              asOf: '2026-12-22T09:15:00Z',
            }),
          );
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      }),
    );

    render(
      <MemoryRouter initialEntries={['/operations/op_evidence']}>
        <Routes>
          <Route path="/operations/:operationId" element={<OperationDetailPage />} />
        </Routes>
      </MemoryRouter>,
    );

    expect(
      await screen.findByRole('heading', { name: 'Engagement evidence' }),
    ).toBeInTheDocument();
    expect(await screen.findByText('run_operation_waiting')).toBeInTheDocument();
    expect(screen.getByText('run_operation_failed')).toBeInTheDocument();
    expect(screen.getByText(/The run failed\./)).toBeInTheDocument();
    expect(
      screen.getByText(/Waiting at step approval in the existing run approval inbox/),
    ).toBeInTheDocument();
    expect(screen.getByText('statement-of-work:draft@1')).toBeInTheDocument();
  });

  it('hides time zone, calendar and risk controls without manage permissions', async () => {
    const calendar = {
      calendarId: 'cal_1',
      organizationId: 'org_1',
      name: 'NY operations',
      description: null,
      timeZone: 'America/New_York',
      weeklyWindows: [{ dayOfWeek: 'mon', start: '09:00', end: '17:00' }],
      dateOverrides: [],
      datedExceptions: [],
      closures: [],
      version: 1,
      createdAt: '2026-12-22T09:00:00Z',
      updatedAt: '2026-12-22T09:00:00Z',
    };
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
        if (url === '/api/auth/me') {
          return Promise.resolve(
            reply({
              ...adminIdentity,
              scopes: ['read'],
              permissions: ['operations.read'],
            }),
          );
        }
        if (url === '/api/operations/organization-time-zone') {
          return Promise.resolve(
            reply({
              organizationId: 'org_1',
              timeZone: 'America/New_York',
              updatedAt: '2026-12-22T09:00:00Z',
              updatedByUserId: 'user_owner',
            }),
          );
        }
        if (url === '/api/operations/calendars') {
          return Promise.resolve(reply({ items: [calendar] }));
        }
        if (url === '/api/operations/risk-policy') {
          return Promise.resolve(
            reply({
              defaultPolicy: {
                organizationId: 'org_1',
                operationTypeKey: null,
                atRiskLeadSeconds: 3600,
                requireIncompleteWork: false,
                updatedAt: '2026-12-22T09:00:00Z',
              },
              operationTypePolicies: [],
            }),
          );
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      }),
    );

    render(
      <MemoryRouter>
        <OperationsCalendarsPage />
      </MemoryRouter>,
    );

    expect(
      await screen.findByRole('heading', { name: 'Organization time zone' }),
    ).toBeInTheDocument();
    expect(await screen.findByText('NY operations')).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Save time zone' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Create calendar' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Edit' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Save risk policy' }),
    ).not.toBeInTheDocument();
    expect(
      screen.getByText(
        'Changing the time zone needs the operations.resources.manage permission.',
      ),
    ).toBeInTheDocument();
  });

  it('updates the organization time zone when permitted', async () => {
    const tracking = stubCalendarsFetch();
    renderCalendarsPage();

    const timeZoneInput = await screen.findByPlaceholderText('UTC');
    await userEvent.type(timeZoneInput, 'America/New_York');
    await userEvent.click(screen.getByRole('button', { name: 'Save time zone' }));
    expect(
      await screen.findByText('Organization time zone updated.'),
    ).toBeInTheDocument();
    expect(tracking.getTimeZone()).toBe('America/New_York');
  });

  it('creates a calendar with default weekly windows when permitted', async () => {
    const tracking = stubCalendarsFetch();
    renderCalendarsPage();

    await userEvent.type(await screen.findByLabelText('Name'), 'Support hours');
    await userEvent.click(
      screen.getByRole('button', { name: 'Create calendar' }),
    );
    expect(await screen.findByText(/Support hours/)).toBeInTheDocument();
    const calendarPosts = tracking.getCalendarPosts();
    expect(calendarPosts).toHaveLength(1);
    expect(calendarPosts[0].name).toBe('Support hours');
    expect(calendarPosts[0].timeZone).toBe('UTC');
    expect(calendarPosts[0].weeklyWindows).toHaveLength(5);
    expect(calendarPosts[0].closures).toEqual([]);
  });

  it('focuses a deep-linked commitment after the operation data loads', async () => {
    let releaseOperation: () => void = () => {};
    const operationFixture = {
      operationId: 'op_commitment',
      organizationId: 'org_1',
      operationTypeKey: 'engagement',
      operationTypeVersion: 1,
      title: 'Commitment engagement',
      description: null,
      state: 'open',
      priority: 'normal',
      coordinatorUserId: null,
      partyId: null,
      fields: {},
      outcomeCode: null,
      cancellationReasonCode: null,
      createdAt: '2026-12-22T09:00:00Z',
      updatedAt: '2026-12-22T09:00:00Z',
    };
    const commitmentFixture = {
      commitmentId: 'cmt_1',
      organizationId: 'org_1',
      operationId: 'op_commitment',
      kind: 'delivery',
      title: 'Deliver report',
      dueAt: '2026-12-30T09:00:00Z',
      serviceWindowStart: null,
      serviceWindowEnd: null,
      timeZone: 'UTC',
      responsiblePartyId: null,
      state: 'open',
      createdAt: '2026-12-22T09:00:00Z',
      updatedAt: '2026-12-22T09:00:00Z',
    };
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/me') {
        return Promise.resolve(reply(adminIdentity));
      }
      if (url === '/api/operations/op_commitment') {
        return new Promise<Response>((resolve) => {
          releaseOperation = () => resolve(reply(operationFixture));
        });
      }
      if (url === '/api/operations/op_commitment/commitments/cmt_1') {
        return Promise.resolve(reply(commitmentFixture));
      }
      if (url === '/api/operations/op_commitment/records?limit=100') {
        return Promise.resolve(reply({ items: [] }));
      }
      if (url === '/api/operations/op_commitment/links') {
        return Promise.resolve(reply({ items: [] }));
      }
      if (url === '/api/operations/op_commitment/timeline?limit=50') {
        return Promise.resolve(reply({ items: [], nextCursor: null }));
      }
      if (url === '/api/operations/record-types?state=published') {
        return Promise.resolve(reply({ items: [] }));
      }
      if (url === '/api/operations/op_commitment/runs') {
        return Promise.resolve(
          reply({ items: [], requests: [], asOf: '2026-12-22T09:00:00Z' }),
        );
      }
      if (url === '/api/operations/op_commitment/evidence') {
        return Promise.resolve(
          reply({ items: [], asOf: '2026-12-22T09:00:00Z' }),
        );
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter
        initialEntries={[
          '/operations/op_commitment?commitment=cmt_1',
        ]}
      >
        <Routes>
          <Route
            path="/operations/:operationId"
            element={<OperationDetailPage />}
          />
        </Routes>
      </MemoryRouter>,
    );

    await waitFor(() =>
      expect(
        fetchMock.mock.calls.some(([input]) =>
          String(input).endsWith('/commitments/cmt_1'),
        ),
      ).toBe(true),
    );
    await new Promise((resolve) => setTimeout(resolve, 0));
    releaseOperation();

    expect(await screen.findByText('Deliver report')).toBeInTheDocument();
    await waitFor(() =>
      expect(document.activeElement?.id).toBe('commitment-cmt_1'),
    );
  });

  describe('Operations resources page', () => {
    const resourceManagerIdentity = {
      ...adminIdentity,
      permissions: [
        ...adminIdentity.permissions,
        'operations.resources.manage',
        'operations.reservations.write',
      ],
    };
    const calendarFixture = {
      calendarId: 'cal_room',
      organizationId: 'org_1',
      name: 'Room hours',
      description: null,
      timeZone: 'UTC',
      weeklyWindows: [{ dayOfWeek: 'mon', start: '09:00', end: '17:00' }],
      dateOverrides: [],
      datedExceptions: [],
      closures: [],
      version: 1,
      createdAt: '2026-12-22T09:00:00Z',
      updatedAt: '2026-12-22T09:00:00Z',
    };
    const resourceTypeFixture = {
      resourceTypeId: 'rty_room',
      organizationId: 'org_1',
      key: 'room',
      name: 'Room',
      description: null,
      capacityShape: 'calendar_time',
      maxCapacity: 2,
      defaultCapacity: 1,
      allowSameOperationOverlap: false,
      defaultSetupBufferSeconds: 0,
      defaultTeardownBufferSeconds: 0,
      defaultMinGapSeconds: 0,
      version: 1,
      createdAt: '2026-12-22T09:00:00Z',
      updatedAt: '2026-12-22T09:00:00Z',
    };
    const resourceFixture = {
      resourceId: 'res_room',
      organizationId: 'org_1',
      resourceTypeId: 'rty_room',
      resourceTypeKey: 'room',
      name: 'Room B',
      description: null,
      status: 'active',
      capacityShape: 'calendar_time',
      timeZone: 'UTC',
      calendarId: 'cal_room',
      referenceType: null,
      referenceId: null,
      capacity: 1,
      location: 'Floor 2',
      weeklyWindows: [],
      exceptions: [],
      setupBufferSeconds: 0,
      teardownBufferSeconds: 0,
      minGapSeconds: 0,
      allowSameOperationOverlap: false,
      version: 1,
      createdAt: '2026-12-22T09:00:00Z',
      updatedAt: '2026-12-22T09:00:00Z',
    };
    const availabilityFixture = {
      resourceId: 'res_room',
      resourceTypeId: 'rty_room',
      capacityShape: 'calendar_time',
      timeZone: 'UTC',
      from: '2026-12-22T09:00:00Z',
      to: '2026-12-22T10:00:00Z',
      asOf: '2026-12-22T08:00:00Z',
      capacity: 1,
      windows: [
        {
          startAt: '2026-12-22T09:00:00Z',
          endAt: '2026-12-22T10:00:00Z',
          remainingCapacity: 1,
        },
      ],
      conflicts: [],
      exceptions: [],
    };
    const reservationFixture = {
      reservationSetId: 'rsv_set_1',
      organizationId: 'org_1',
      status: 'held',
      version: 1,
      operationId: 'op_1',
      commitmentId: null,
      workItemId: 'wi_1',
      holdExpiresAt: '2026-12-22T08:15:00Z',
      createdAt: '2026-12-22T08:00:00Z',
      updatedAt: '2026-12-22T08:00:00Z',
      cancelledAt: null,
      fulfilledAt: null,
      noShowAt: null,
      items: [
        {
          reservationId: 'rsv_1',
          organizationId: 'org_1',
          reservationSetId: 'rsv_set_1',
          resourceId: 'res_room',
          resourceTypeId: 'rty_room',
          operationId: 'op_1',
          commitmentId: null,
          workItemId: 'wi_1',
          quantity: 1,
          startAt: '2026-12-22T09:00:00Z',
          endAt: '2026-12-22T10:00:00Z',
          blockedStartAt: '2026-12-22T09:00:00Z',
          blockedEndAt: '2026-12-22T10:00:00Z',
          status: 'held',
          version: 1,
          holdExpiresAt: '2026-12-22T08:15:00Z',
          setupBufferSeconds: 0,
          teardownBufferSeconds: 0,
          minGapSeconds: 0,
          createdAt: '2026-12-22T08:00:00Z',
          updatedAt: '2026-12-22T08:00:00Z',
        },
      ],
    };

    it('shows resources, availability, reservations and operation or work item links', async () => {
      vi.stubGlobal(
        'fetch',
        vi.fn((input: RequestInfo | URL) => {
          const url = String(input);
          if (url === '/api/auth/me') {
            return Promise.resolve(reply(resourceManagerIdentity));
          }
          if (url === '/api/operations/resource-types') {
            return Promise.resolve(reply({ items: [resourceTypeFixture] }));
          }
          if ((url === '/api/operations/resources' || url.startsWith('/api/operations/resources?'))) {
            return Promise.resolve(reply({ items: [resourceFixture] }));
          }
          if (url.startsWith('/api/operations/resources/res_room/availability')) {
            return Promise.resolve(reply(availabilityFixture));
          }
          if (url === '/api/operations/calendars') {
            return Promise.resolve(reply({ items: [calendarFixture] }));
          }
          if (url.startsWith('/api/operations/reservations?')) {
            return Promise.resolve(reply({ items: [reservationFixture] }));
          }
          return Promise.resolve(reply({ error: 'not found' }, 404));
        }),
      );

      render(
        <MemoryRouter>
          <OperationsResourcesPage />
        </MemoryRouter>,
      );

      expect(
        await screen.findByRole('heading', { name: 'Resources & reservations' }),
      ).toBeInTheDocument();
      expect(await screen.findByText('Room B')).toBeInTheDocument();
      expect(await screen.findByText(/remaining capacity 1/)).toBeInTheDocument();
      expect(screen.getByText(/rsv_set_1/)).toBeInTheDocument();
      expect(screen.getByRole('link', { name: 'Operation op_1' })).toHaveAttribute(
        'href',
        '/operations/op_1',
      );
      expect(
        screen.getByRole('link', { name: 'Work item wi_1' }),
      ).toHaveAttribute('href', '/operations/work-items/wi_1');
    });

    it('hides management and reservation controls without permissions', async () => {
      vi.stubGlobal(
        'fetch',
        vi.fn((input: RequestInfo | URL) => {
          const url = String(input);
          if (url === '/api/auth/me') {
            return Promise.resolve(
              reply({ ...adminIdentity, scopes: ['read'], permissions: ['operations.read'] }),
            );
          }
          if (url === '/api/operations/resource-types') {
            return Promise.resolve(reply({ items: [] }));
          }
          if (url.startsWith('/api/operations/resources')) {
            return Promise.resolve(reply({ items: [] }));
          }
          if (url === '/api/operations/calendars') {
            return Promise.resolve(reply({ items: [] }));
          }
          if (url.startsWith('/api/operations/reservations?')) {
            return Promise.resolve(reply({ items: [] }));
          }
          return Promise.resolve(reply({ error: 'not found' }, 404));
        }),
      );

      render(
        <MemoryRouter>
          <OperationsResourcesPage />
        </MemoryRouter>,
      );

      expect(await screen.findByText('No resources yet.')).toBeInTheDocument();
      expect(
        screen.queryByRole('button', { name: 'Create resource type' }),
      ).not.toBeInTheDocument();
      expect(
        screen.queryByRole('button', { name: 'Hold reservation' }),
      ).not.toBeInTheDocument();
      expect(
        screen.getByText(/operations.reservations.write permission/),
      ).toBeInTheDocument();
    });

    it('shows conflict details and separate alternative slots', async () => {
      vi.stubGlobal(
        'fetch',
        vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
          const url = String(input);
          if (url === '/api/auth/me') {
            return Promise.resolve(reply(resourceManagerIdentity));
          }
          if (url === '/api/operations/resource-types') {
            return Promise.resolve(reply({ items: [resourceTypeFixture] }));
          }
          if ((url === '/api/operations/resources' || url.startsWith('/api/operations/resources?'))) {
            return Promise.resolve(reply({ items: [resourceFixture] }));
          }
          if (url.startsWith('/api/operations/resources/res_room/availability')) {
            return Promise.resolve(
              reply({ ...availabilityFixture, windows: [] }),
            );
          }
          if (url.startsWith('/api/operations/resources/res_room/alternatives')) {
            return Promise.resolve(
              reply({
                resourceId: 'res_room',
                from: '2026-12-22T09:00:00Z',
                to: '2026-12-22T10:00:00Z',
                asOf: '2026-12-22T08:00:00Z',
                quantity: 1,
                alternatives: [
                  {
                    resourceId: 'res_room',
                    startAt: '2026-12-22T10:00:00Z',
                    endAt: '2026-12-22T11:00:00Z',
                    quantity: 1,
                    remainingCapacity: 1,
                  },
                ],
              }),
            );
          }
          if (url === '/api/operations/calendars') {
            return Promise.resolve(reply({ items: [calendarFixture] }));
          }
          if (url.startsWith('/api/operations/reservations?')) {
            return Promise.resolve(reply({ items: [] }));
          }
          if (url === '/api/operations/reservations' && init?.method === 'POST') {
            return Promise.resolve(
              reply(
                {
                  type: 'https://storyforge.local/problems/operations-reservation-conflict',
                  title: 'Conflict',
                  status: 409,
                  code: 'operations.reservation-conflict',
                  detail: 'Room B is already reserved.',
                  failingResourceId: 'res_room',
                  competingReservationIds: ['rsv_competing'],
                },
                409,
              ),
            );
          }
          return Promise.resolve(reply({ error: 'not found' }, 404));
        }),
      );

      render(
        <MemoryRouter>
          <OperationsResourcesPage />
        </MemoryRouter>,
      );

      expect(await screen.findByText('Room B')).toBeInTheDocument();
      await userEvent.click(
        screen.getByRole('button', { name: 'Hold reservation' }),
      );
      expect(
        await screen.findByRole('heading', { name: 'Reservation conflict' }),
      ).toBeInTheDocument();
      expect(screen.getByText('operations.reservation-conflict')).toBeInTheDocument();
      expect(screen.getByText(/rsv_competing/)).toBeInTheDocument();
      expect(screen.getByText(/Failing resource:/)).toHaveTextContent('res_room');
      expect(
        await screen.findByRole('heading', { name: 'Alternative slots' }),
      ).toBeInTheDocument();
      expect(await screen.findByText(/remaining capacity 1/)).toBeInTheDocument();
    });

    it('holds a reservation and refreshes the reservation list', async () => {
      const reservations: Array<Record<string, unknown>> = [];
      const created = {
        ...reservationFixture,
        reservationSetId: 'rsv_set_created',
        operationId: null,
        workItemId: null,
        items: [
          {
            ...reservationFixture.items[0],
            reservationId: 'rsv_created',
            reservationSetId: 'rsv_set_created',
            operationId: null,
            workItemId: null,
          },
        ],
      };
      vi.stubGlobal(
        'fetch',
        vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
          const url = String(input);
          if (url === '/api/auth/me') {
            return Promise.resolve(reply(resourceManagerIdentity));
          }
          if (url === '/api/operations/resource-types') {
            return Promise.resolve(reply({ items: [resourceTypeFixture] }));
          }
          if ((url === '/api/operations/resources' || url.startsWith('/api/operations/resources?'))) {
            return Promise.resolve(reply({ items: [resourceFixture] }));
          }
          if (url.startsWith('/api/operations/resources/res_room/availability')) {
            return Promise.resolve(reply(availabilityFixture));
          }
          if (url === '/api/operations/calendars') {
            return Promise.resolve(reply({ items: [calendarFixture] }));
          }
          if (url === '/api/operations/reservations' && init?.method === 'POST') {
            reservations.push(created);
            return Promise.resolve(reply(created, 201, { ETag: '"rsv_set_created-v1"' }));
          }
          if (url.startsWith('/api/operations/reservations?')) {
            return Promise.resolve(reply({ items: reservations }));
          }
          return Promise.resolve(reply({ error: 'not found' }, 404));
        }),
      );

      render(
        <MemoryRouter>
          <OperationsResourcesPage />
        </MemoryRouter>,
      );

      expect(await screen.findByText('Room B')).toBeInTheDocument();
      await userEvent.click(
        screen.getByRole('button', { name: 'Hold reservation' }),
      );
      expect(await screen.findByText('Reservation held.')).toBeInTheDocument();
      expect(await screen.findByText(/rsv_set_created/)).toBeInTheDocument();
    });

    it('loads and focuses a deep-linked reservation outside the current range', async () => {
      const futureReservation = {
        ...reservationFixture,
        reservationSetId: 'rsv_set_future',
        items: [
          {
            ...reservationFixture.items[0],
            reservationId: 'rsv_future',
            reservationSetId: 'rsv_set_future',
          },
        ],
      };
      vi.stubGlobal(
        'fetch',
        vi.fn((input: RequestInfo | URL) => {
          const url = String(input);
          if (url === '/api/auth/me') {
            return Promise.resolve(reply(resourceManagerIdentity));
          }
          if (url === '/api/operations/resource-types') {
            return Promise.resolve(reply({ items: [resourceTypeFixture] }));
          }
          if (
            url === '/api/operations/resources' ||
            url.startsWith('/api/operations/resources?')
          ) {
            return Promise.resolve(reply({ items: [resourceFixture] }));
          }
          if (url.startsWith('/api/operations/resources/res_room/availability')) {
            return Promise.resolve(reply(availabilityFixture));
          }
          if (url === '/api/operations/calendars') {
            return Promise.resolve(reply({ items: [calendarFixture] }));
          }
          if (url.startsWith('/api/operations/reservations?')) {
            return Promise.resolve(reply({ items: [] }));
          }
          if (url === '/api/operations/reservations/rsv_set_future') {
            return Promise.resolve(reply(futureReservation));
          }
          return Promise.resolve(reply({ error: 'not found' }, 404));
        }),
      );

      render(
        <MemoryRouter
          initialEntries={['/operations/resources?reservationSetId=rsv_set_future']}
        >
          <OperationsResourcesPage />
        </MemoryRouter>,
      );

      expect(await screen.findByText(/rsv_set_future/)).toBeInTheDocument();
      const anchor = document.getElementById('reservation-set-rsv_set_future');
      expect(anchor).toHaveAttribute('aria-current', 'true');
      await waitFor(() =>
        expect(document.activeElement?.id).toBe('reservation-set-rsv_set_future'),
      );
    });
  });
});
