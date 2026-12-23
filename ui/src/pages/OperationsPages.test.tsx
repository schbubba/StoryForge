import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import type {
  DecisionInboxItem,
  DefinitionSummary,
  Operation,
  OperationRecord,
  OperationsTimelineEntry,
  Party,
  Queue,
  RecordTypeDefinition,
  Team,
  WorkItem,
  WorkItemDecision,
} from '../api/operationsApi';
import { reply } from '../test/reply';
import { DecisionsPage } from './DecisionsPage';
import { DefinitionsPage } from './DefinitionsPage';
import { OperationDetailPage } from './OperationDetailPage';
import { OperationsCalendarsPage } from './OperationsCalendarsPage';
import { OperationsResourcesPage } from './OperationsResourcesPage';
import { OperationsTodayPage } from './OperationsTodayPage';
import { QueueDetailPage } from './QueueDetailPage';
import { QueuesPage } from './QueuesPage';
import { WorkItemDetailPage } from './WorkItemDetailPage';
import { WorkItemsPage } from './WorkItemsPage';

const adminIdentity = {
  mode: 'Local',
  actor: 'owner',
  scopes: ['read', 'admin'],
  kind: 'owner',
  userId: 'user_owner',
  displayName: 'Owner',
  activeOrganizationId: 'org_1',
  permissions: [
    'project.read',
    'operations.read',
    'operations.definitions.read',
    'operations.write',
    'operations.work.write',
    'operations.work.assign',
    'operations.decision.review',
    'operations.definitions.manage',
  ],
};

const readOnlyIdentity = {
  ...adminIdentity,
  scopes: ['read'],
  permissions: ['operations.read'],
};

const emptyToday = {
  asOf: '2026-12-22T15:00:00Z',
  timeZone: 'UTC',
  dayStart: '2026-12-22T00:00:00Z',
  dayEnd: '2026-12-23T00:00:00Z',
  dueToday: [],
  dueCommitments: [],
  waitingDecisions: [],
};

const emptyOverdue = {
  asOf: '2026-12-22T15:00:00Z',
  timeZone: 'UTC',
  workItems: [],
  commitments: [],
  decisions: [],
};

const emptyAtRisk = {
  asOf: '2026-12-22T15:00:00Z',
  timeZone: 'UTC',
  items: [],
};

const emptyBottlenecks = {
  asOf: '2026-12-22T15:00:00Z',
  timeZone: 'UTC',
  upcomingWindowEnd: '2026-12-23T15:00:00Z',
  oldestOpenAgeSeconds: 0,
  oldestOpenCreatedAt: null,
  openWorkItems: 0,
  overdueWorkItems: 0,
  upcomingDueWorkItems: 0,
  overdueCommitments: 0,
  openDecisions: 0,
  queues: [],
};

function jsonBody(init?: RequestInit): Record<string, unknown> {
  if (!init?.body || typeof init.body !== 'string') {
    return {};
  }
  return JSON.parse(init.body) as Record<string, unknown>;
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

  it('completes the pilot flow from explicit sample import to recorded decision', async () => {
    const state: {
      operationTypes: DefinitionSummary[];
      recordTypes: DefinitionSummary[];
      operations: Operation[];
      records: OperationRecord[];
      workItems: WorkItem[];
      decisions: WorkItemDecision[];
      parties: Party[];
      queues: Queue[];
      teams: Team[];
      timeline: OperationsTimelineEntry[];
      counters: number;
    } = {
      operationTypes: [],
      recordTypes: [],
      operations: [],
      records: [],
      workItems: [],
      decisions: [],
      parties: [],
      queues: [],
      teams: [],
      timeline: [],
      counters: 0,
    };
    const addTimeline = (
      operationId: string | null | undefined,
      eventType: string,
      links: OperationsTimelineEntry['links'],
    ) => {
      if (!operationId) {
        return;
      }
      state.timeline.push({
        sequence: state.timeline.length + 1,
        timelineId: `tl_${state.timeline.length + 1}`,
        operationId,
        entityType: 'operation',
        entityId: operationId,
        eventType,
        actorType: 'human',
        actorId: 'user_owner',
        summaryCode: eventType,
        metadata: {},
        links,
        occurredAt: '2026-12-22T09:00:00Z',
      });
    };
    const recordTypeDefinition: RecordTypeDefinition = {
      organizationId: 'org_1',
      definitionKind: 'record_type',
      typeKey: 'engagement_intake',
      version: 1,
      label: 'Engagement intake',
      description: 'Typed intake',
      state: 'published',
      createdAt: '2026-12-22T09:00:00Z',
      updatedAt: '2026-12-22T09:00:00Z',
      publishedAt: '2026-12-22T09:00:00Z',
      schema: {
        initialState: 'draft',
        states: ['draft', 'submitted', 'reviewed'],
        fields: [
          { name: 'client_name', type: 'text', required: true },
          {
            name: 'urgency',
            type: 'enum',
            required: true,
            enumValues: ['low', 'normal', 'high'],
          },
          { name: 'intake_summary', type: 'long_text', required: false },
        ],
      },
    };
    const nextId = (prefix: string) => {
      state.counters += 1;
      return `${prefix}_${state.counters}`;
    };
    const inboxFor = (decision: WorkItemDecision): DecisionInboxItem => {
      const workItem = state.workItems.find(
        (item) => item.workItemId === decision.workItemId,
      );
      return {
        decision,
        workItemTitle: workItem?.title ?? 'Unknown work item',
        workItemStatus: workItem?.status ?? 'unknown',
      };
    };

    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = new URL(String(input), 'http://localhost');
        const path = url.pathname;
        const method = (init?.method ?? 'GET').toUpperCase();
        const body = jsonBody(init);

        if (path === '/api/auth/me') {
          return Promise.resolve(reply(adminIdentity));
        }
        if (path === '/api/operations/definition-samples') {
          return Promise.resolve(
            reply({
              samples: [
                {
                  sampleKey: 'professional-services',
                  version: 'v1',
                  title: 'Professional services client intake',
                },
              ],
            }),
          );
        }
        if (
          path === '/api/operations/definition-samples/import' &&
          method === 'POST'
        ) {
          state.operationTypes = [
            {
              organizationId: 'org_1',
              definitionKind: 'operation_type',
              typeKey: 'engagement',
              version: 1,
              label: 'Engagement',
              description: 'Client engagement',
              state: 'published',
              createdAt: '2026-12-22T09:00:00Z',
              updatedAt: '2026-12-22T09:00:00Z',
              publishedAt: '2026-12-22T09:00:00Z',
            },
          ];
          state.recordTypes = [
            {
              organizationId: 'org_1',
              definitionKind: 'record_type',
              typeKey: 'engagement_intake',
              version: 1,
              label: 'Engagement intake',
              description: 'Typed intake',
              state: 'published',
              createdAt: '2026-12-22T09:00:00Z',
              updatedAt: '2026-12-22T09:00:00Z',
              publishedAt: '2026-12-22T09:00:00Z',
            },
          ];
          return Promise.resolve(
            reply({
              sampleKey: body.sampleKey,
              version: body.version,
              operationTypes: [
                { typeKey: 'engagement', version: 1, state: 'published', reused: false },
              ],
              recordTypes: [
                {
                  typeKey: 'engagement_intake',
                  version: 1,
                  state: 'published',
                  reused: false,
                },
              ],
            }),
          );
        }
        if (path === '/api/operations/operation-types') {
          return Promise.resolve(reply({ items: state.operationTypes }));
        }
        if (path === '/api/operations/record-types') {
          return Promise.resolve(reply({ items: state.recordTypes }));
        }
        if (path === '/api/operations/record-types/engagement_intake') {
          return Promise.resolve(reply(recordTypeDefinition));
        }
        if (path === '/api/operations/today') {
          return Promise.resolve(
            reply({
              ...emptyToday,
              dueToday: state.workItems.filter(
                (item) => item.status !== 'done' && item.status !== 'cancelled',
              ),
              waitingDecisions: state.decisions
                .filter((decision) => decision.status === 'open')
                .map(inboxFor),
            }),
          );
        }
        if (path === '/api/operations/overdue') {
          return Promise.resolve(
            reply({
              ...emptyOverdue,
              workItems: state.workItems.filter(
                (item) =>
                  item.status !== 'done' &&
                  item.status !== 'cancelled' &&
                  Boolean(item.dueAt) &&
                  String(item.dueAt) < '2026-12-22T15:00:00Z',
              ),
            }),
          );
        }
        if (path === '/api/operations/views/at-risk') {
          return Promise.resolve(reply(emptyAtRisk));
        }
        if (path === '/api/operations/views/bottlenecks') {
          return Promise.resolve(reply(emptyBottlenecks));
        }
        if (path === '/api/operations/parties' && method === 'GET') {
          return Promise.resolve(reply({ items: state.parties }));
        }
        if (path === '/api/operations/parties' && method === 'POST') {
          const party: Party = {
            partyId: nextId('party'),
            organizationId: 'org_1',
            displayName: String(body.displayName ?? ''),
            kind: String(body.kind ?? 'organization'),
            contactReference: null,
            linkedRecordId: null,
            createdAt: '2026-12-22T09:00:00Z',
            updatedAt: '2026-12-22T09:00:00Z',
          };
          state.parties.push(party);
          return Promise.resolve(reply(party, 201));
        }
        if (path === '/api/operations/decisions') {
          const status = url.searchParams.get('status');
          return Promise.resolve(
            reply({
              items: state.decisions
                .filter((decision) => !status || decision.status === status)
                .map(inboxFor),
            }),
          );
        }
        if (path === '/api/operations' && method === 'POST') {
          const operation: Operation = {
            operationId: nextId('op'),
            organizationId: 'org_1',
            operationTypeKey: String(body.operationTypeKey ?? 'engagement'),
            operationTypeVersion: 1,
            title: String(body.title ?? ''),
            description: null,
            state: 'open',
            priority: String(body.priority ?? 'normal'),
            coordinatorUserId: null,
            partyId: (body.partyId as string | undefined) ?? null,
            fields: (body.fields as Record<string, unknown>) ?? {},
            outcomeCode: null,
            cancellationReasonCode: null,
            createdAt: '2026-12-22T09:00:00Z',
            updatedAt: '2026-12-22T09:00:00Z',
          };
          state.operations.push(operation);
          addTimeline(operation.operationId, 'operation.created', [
            { type: 'operation', id: operation.operationId },
          ]);
          return Promise.resolve(reply(operation, 201));
        }
        if (path === '/api/operations' && method === 'GET') {
          return Promise.resolve(reply({ items: state.operations }));
        }
        if (/^\/api\/operations\/op_\d+$/.test(path) && method === 'GET') {
          const id = path.split('/').pop();
          const operation = state.operations.find(
            (item) => item.operationId === id,
          );
          return Promise.resolve(
            operation
              ? reply(operation)
              : reply({ error: 'Operation not found.' }, 404),
          );
        }
        if (/^\/api\/operations\/op_\d+\/runs$/.test(path)) {
          return Promise.resolve(reply({ items: [], requests: [], asOf: '2026-12-22T09:00:00Z' }));
        }
        if (/^\/api\/operations\/op_\d+\/evidence$/.test(path)) {
          return Promise.resolve(reply({ items: [], asOf: '2026-12-22T09:00:00Z' }));
        }
        if (/^\/api\/operations\/op_\d+\/records$/.test(path)) {
          const operationId = path.split('/')[3];
          if (method === 'POST') {
            const record: OperationRecord = {
              recordId: nextId('rec'),
              organizationId: 'org_1',
              operationId,
              recordTypeKey: String(body.recordTypeKey ?? ''),
              recordTypeVersion: 1,
              state: String(body.state ?? 'draft'),
              data: (body.data as Record<string, unknown>) ?? {},
              ownerUserId: 'user_owner',
              relations: [],
              createdAt: '2026-12-22T09:05:00Z',
              updatedAt: '2026-12-22T09:05:00Z',
            };
            state.records.push(record);
            addTimeline(operationId, 'record.created', [
              { type: 'operation', id: operationId },
              { type: 'record', id: record.recordId },
            ]);
            return Promise.resolve(reply(record, 201));
          }
          return Promise.resolve(reply({ items: state.records }));
        }
        if (/^\/api\/operations\/op_\d+\/links$/.test(path)) {
          return Promise.resolve(reply({ items: [] }));
        }
        if (/^\/api\/operations\/op_\d+\/timeline$/.test(path)) {
          const operationId = path.split('/')[3];
          return Promise.resolve(
            reply({
              items: state.timeline.filter(
                (entry) => entry.operationId === operationId,
              ),
              nextCursor: null,
            }),
          );
        }
        if (path === '/api/operations/work-items' && method === 'POST') {
          const item: WorkItem = {
            workItemId: nextId('wi'),
            organizationId: 'org_1',
            operationId: (body.operationId as string | undefined) ?? null,
            queueId: (body.queueId as string | undefined) ?? null,
            kind: String(body.kind ?? 'task'),
            title: String(body.title ?? ''),
            description: null,
            status: 'open',
            priority: String(body.priority ?? 'normal'),
            assigneeType: null,
            assigneeId: null,
            dueAt: (body.dueAt as string | undefined) ?? null,
            readyForCompletion: true,
            completionBlockers: [],
            version: 1,
            createdAt: '2026-12-22T09:10:00Z',
            updatedAt: '2026-12-22T09:10:00Z',
          };
          state.workItems.push(item);
          addTimeline(item.operationId, 'work_item.created', [
            { type: 'operation', id: item.operationId ?? '' },
            { type: 'work_item', id: item.workItemId },
          ]);
          return Promise.resolve(reply(item, 201));
        }
        if (path === '/api/operations/work-items' && method === 'GET') {
          const status = url.searchParams.get('status');
          const operationId = url.searchParams.get('operationId');
          const queueId = url.searchParams.get('queueId');
          return Promise.resolve(
            reply({
              items: state.workItems.filter(
                (item) =>
                  (!status || item.status === status) &&
                  (!operationId || item.operationId === operationId) &&
                  (!queueId || item.queueId === queueId),
              ),
            }),
          );
        }
        const workItemMatch = /^\/api\/operations\/work-items\/(wi_\d+)(\/.*)?$/.exec(
          path,
        );
        if (workItemMatch) {
          const workItem = state.workItems.find(
            (item) => item.workItemId === workItemMatch[1],
          );
          if (!workItem) {
            return Promise.resolve(reply({ error: 'Work item not found.' }, 404));
          }
          const action = workItemMatch[2] ?? '';
          if (action === '' && method === 'GET') {
            return Promise.resolve(reply(workItem));
          }
          if (action === '/decisions' && method === 'GET') {
            return Promise.resolve(
              reply({
                items: state.decisions.filter(
                  (decision) => decision.workItemId === workItem.workItemId,
                ),
              }),
            );
          }
          if (action === '/runs' && method === 'GET') {
            return Promise.resolve(
              reply({ items: [], requests: [], asOf: '2026-12-22T09:00:00Z' }),
            );
          }
          if (action === '/evidence' && method === 'GET') {
            return Promise.resolve(
              reply({ items: [], asOf: '2026-12-22T09:00:00Z' }),
            );
          }
          if (action === '/timeline' && method === 'GET') {
            return Promise.resolve(
              reply({
                items: state.timeline.filter((entry) =>
                  entry.links.some(
                    (link) =>
                      link.type === 'work_item' &&
                      link.id === workItem.workItemId,
                  ),
                ),
              }),
            );
          }
          if (action === '/complete' && method === 'POST') {
            if (!workItem.readyForCompletion) {
              return Promise.resolve(
                reply({ error: 'A linked successful run is required.' }, 409),
              );
            }
            workItem.status = 'done';
            workItem.completedAt = '2026-12-22T09:15:00Z';
            workItem.version += 1;
            return Promise.resolve(reply(workItem));
          }
          if (action === '/transition' && method === 'POST') {
            workItem.status = String(body.status ?? workItem.status);
            workItem.version += 1;
            workItem.updatedAt = '2026-12-22T09:11:00Z';
            return Promise.resolve(reply(workItem));
          }
          if ((action === '/assign' || action === '/reassign') && method === 'POST') {
            workItem.assigneeType = String(body.assigneeType);
            workItem.assigneeId = String(body.assigneeId);
            workItem.version += 1;
            workItem.updatedAt = '2026-12-22T09:12:00Z';
            addTimeline(workItem.operationId, 'work_item.assigned', [
              { type: 'operation', id: workItem.operationId ?? '' },
              { type: 'work_item', id: workItem.workItemId },
            ]);
            return Promise.resolve(reply(workItem));
          }
          if (action === '/decision' && method === 'POST') {
            if (typeof body.decisionId === 'string') {
              const decision = state.decisions.find(
                (item) => item.decisionId === body.decisionId,
              );
              if (!decision) {
                return Promise.resolve(reply({ error: 'Decision not found.' }, 404));
              }
              decision.status = 'recorded';
              decision.outcome = String(body.outcome ?? '');
              decision.note = (body.note as string | undefined) ?? null;
              decision.deciderUserId = 'user_owner';
              decision.decidedAt = '2026-12-22T09:14:00Z';
              decision.updatedAt = '2026-12-22T09:14:00Z';
              workItem.status = 'in_progress';
              workItem.version += 1;
              addTimeline(workItem.operationId, 'decision.recorded', [
                { type: 'operation', id: workItem.operationId ?? '' },
                { type: 'decision', id: decision.decisionId },
              ]);
              return Promise.resolve(reply({ decision, workItem }));
            }
            const decision: WorkItemDecision = {
              decisionId: nextId('dec'),
              organizationId: 'org_1',
              workItemId: workItem.workItemId,
              operationId: workItem.operationId,
              prompt: String(body.prompt ?? ''),
              dueAt: (body.dueAt as string | undefined) ?? null,
              status: 'open',
              outcome: null,
              note: null,
              deciderUserId: null,
              createdByUserId: 'user_owner',
              createdAt: '2026-12-22T09:13:00Z',
              updatedAt: '2026-12-22T09:13:00Z',
              decidedAt: null,
            };
            state.decisions.push(decision);
            workItem.status = 'waiting_for_decision';
            workItem.version += 1;
            addTimeline(workItem.operationId, 'decision.requested', [
              { type: 'operation', id: workItem.operationId ?? '' },
              { type: 'decision', id: decision.decisionId },
            ]);
            return Promise.resolve(reply({ decision, workItem }, 201));
          }
        }
        if (path === '/api/operations/queues' && method === 'GET') {
          return Promise.resolve(reply({ items: state.queues }));
        }
        if (path === '/api/operations/queues' && method === 'POST') {
          const queue: Queue = {
            queueId: nextId('queue'),
            organizationId: 'org_1',
            name: String(body.name ?? ''),
            description: (body.description as string | undefined) ?? null,
            status: 'active',
            memberUserIds: [],
            createdAt: '2026-12-22T09:00:00Z',
            updatedAt: '2026-12-22T09:00:00Z',
          };
          state.queues.push(queue);
          return Promise.resolve(reply(queue, 201));
        }
        if (/^\/api\/operations\/queues\/queue_\d+$/.test(path) && method === 'GET') {
          const id = path.split('/').pop();
          const queue = state.queues.find((item) => item.queueId === id);
          return Promise.resolve(
            queue ? reply(queue) : reply({ error: 'Queue not found.' }, 404),
          );
        }
        if (path === '/api/operations/teams' && method === 'GET') {
          return Promise.resolve(reply({ items: state.teams }));
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    const user = userEvent.setup();
    render(
      <MemoryRouter initialEntries={['/operations/definitions']}>
        <Routes>
          <Route path="/operations" element={<OperationsTodayPage />} />
          <Route path="/operations/definitions" element={<DefinitionsPage />} />
          <Route
            path="/operations/:operationId"
            element={<OperationDetailPage />}
          />
          <Route path="/operations/work-items" element={<WorkItemsPage />} />
          <Route
            path="/operations/work-items/:workItemId"
            element={<WorkItemDetailPage />}
          />
          <Route path="/operations/decisions" element={<DecisionsPage />} />
          <Route path="/operations/queues" element={<QueuesPage />} />
          <Route
            path="/operations/queues/:queueId"
            element={<QueueDetailPage />}
          />
        </Routes>
      </MemoryRouter>,
    );

    // Explicit sample import from the read-only definitions view.
    expect(
      await screen.findByText('Professional services client intake'),
    ).toBeInTheDocument();
    await user.click(
      screen.getByRole('button', {
        name: 'Import sample professional-services v1',
      }),
    );
    expect(
      await screen.findByText(/Imported professional-services v1/),
    ).toBeInTheDocument();
    expect(await screen.findAllByText('engagement_intake')).not.toHaveLength(0);
    const importCall = fetchMock.mock.calls.find(([input]) =>
      String(input).includes('/definition-samples/import'),
    );
    expect(importCall?.[1]?.headers).toMatchObject({
      'Idempotency-Key': expect.stringContaining('definition-sample'),
    });

    // Create a client, then an engagement operation for that client.
    await user.click(screen.getByRole('link', { name: 'Today' }));
    expect(
      await screen.findByText('No operations yet. Create one below.'),
    ).toBeInTheDocument();
    expect(screen.getByText('No clients yet.')).toBeInTheDocument();
    await user.type(screen.getByLabelText('Client name'), 'Acme Corp');
    await user.click(screen.getByRole('button', { name: 'Create client' }));
    await waitFor(() => expect(state.parties).toHaveLength(1));
    await user.selectOptions(
      screen.getByLabelText('Client (party, optional)'),
      state.parties[0].partyId,
    );
    await user.type(screen.getByLabelText('Title'), 'Acme engagement');
    await user.click(screen.getByRole('button', { name: 'Create operation' }));
    expect(
      await screen.findByRole('heading', { name: 'Acme engagement' }),
    ).toBeInTheDocument();
    expect(state.operations[0].partyId).toBe(state.parties[0].partyId);
    const operationId = state.operations[0].operationId;
    expect(await screen.findByText('operation.created')).toBeInTheDocument();
    expect(
      screen.getByRole('link', { name: `operation ${operationId}` }),
    ).toHaveAttribute('href', `/operations/${operationId}`);

    // Add the typed intake record using fields from the record type definition.
    await user.type(await screen.findByLabelText('client_name'), 'Acme');
    await user.selectOptions(screen.getByLabelText('urgency'), 'normal');
    await user.click(screen.getByRole('button', { name: 'Add record' }));
    expect(await screen.findByText(/client_name: Acme/)).toBeInTheDocument();
    expect(state.records).toHaveLength(1);
    expect(state.records[0].recordTypeKey).toBe('engagement_intake');
    expect(state.records[0].data).toEqual({
      client_name: 'Acme',
      urgency: 'normal',
    });

    // Route work into a queue, then transition, assign to a human and request a decision.
    await user.click(screen.getByRole('link', { name: 'Queues' }));
    expect(
      await screen.findByRole('heading', { name: 'Queues' }),
    ).toBeInTheDocument();
    expect(screen.getByText('No queues yet.')).toBeInTheDocument();
    await user.type(screen.getByLabelText('Name'), 'Intake queue');
    await user.click(screen.getByRole('button', { name: 'Create queue' }));
    expect(
      await screen.findByRole('heading', { name: 'Intake queue' }),
    ).toBeInTheDocument();
    expect(state.queues[0].name).toBe('Intake queue');

    await user.click(screen.getByRole('link', { name: 'Work items' }));
    expect(
      await screen.findByText('No work items match this view.'),
    ).toBeInTheDocument();
    await user.type(screen.getByLabelText('Title'), 'Prepare intake pack');
    await user.type(screen.getByLabelText('Operation ID (optional)'), operationId);
    await user.selectOptions(
      screen.getByLabelText('Queue (optional)'),
      state.queues[0].queueId,
    );
    await user.type(
      screen.getByLabelText('Due at (ISO 8601, optional)'),
      '2026-12-22T08:00:00Z',
    );
    await user.click(screen.getByRole('button', { name: 'Create work item' }));
    expect(
      await screen.findByRole('heading', { name: 'Prepare intake pack' }),
    ).toBeInTheDocument();
    expect(state.workItems[0].operationId).toBe(operationId);
    expect(state.workItems[0].queueId).toBe(state.queues[0].queueId);
    expect(state.workItems[0].dueAt).toBe('2026-12-22T08:00:00.000Z');

    await user.selectOptions(screen.getByLabelText('Target status'), 'in_progress');
    await user.click(screen.getByRole('button', { name: 'Assign' }));
    await waitFor(() =>
      expect(state.workItems[0].assigneeType).toBe('person'),
    );
    expect(state.workItems[0].assigneeId).toBe('user_owner');
    expect(await screen.findByText('person: user_owner')).toBeInTheDocument();

    await user.type(screen.getByLabelText('Prompt'), 'Approve intake?');
    await user.click(screen.getByRole('button', { name: 'Request decision' }));
    expect(await screen.findByText('Approve intake?')).toBeInTheDocument();
    expect(state.workItems[0].status).toBe('waiting_for_decision');

    // Record the standalone decision from the decision inbox.
    await user.click(screen.getByRole('link', { name: 'Decisions' }));
    expect(
      await screen.findByRole('heading', { name: 'Decision inbox' }),
    ).toBeInTheDocument();
    expect(await screen.findByText('Prepare intake pack')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Record decision' }));
    await waitFor(() => expect(state.decisions[0].status).toBe('recorded'));
    expect(state.decisions[0].outcome).toBe('approved');
    await user.selectOptions(screen.getByLabelText('Status'), 'recorded');
    await waitFor(() =>
      expect(
        screen.queryByText(/No decisions match this filter\./),
      ).not.toBeInTheDocument(),
    );
    expect(
      await screen.findByText(
        (_content, element) =>
          element?.tagName === 'P' &&
          (element.textContent?.includes('approved') ?? false),
      ),
    ).toBeInTheDocument();

    // The result shows in Today and Overdue views, and on the operation timeline.
    await user.click(screen.getByRole('link', { name: 'Today' }));
    expect(
      await screen.findByRole('heading', { name: 'Operations today' }),
    ).toBeInTheDocument();
    expect(await screen.findByText('Overdue')).toBeInTheDocument();
    expect(
      (await screen.findAllByText('Prepare intake pack')).length,
    ).toBeGreaterThan(0);
    await user.click(screen.getByRole('link', { name: 'Acme engagement' }));
    expect(
      await screen.findByRole('heading', { name: 'Acme engagement' }),
    ).toBeInTheDocument();
    expect(await screen.findByText('record.created')).toBeInTheDocument();
    expect(await screen.findByText('decision.requested')).toBeInTheDocument();
    expect(await screen.findByText('decision.recorded')).toBeInTheDocument();
  });

  it('shows linked run waiting and failed states, artifact evidence, blockers, and completion on a work item', async () => {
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
      readyForCompletion: false,
      completionBlockers: [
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
        if (url === '/api/operations/queues?limit=100') {
          return Promise.resolve(reply({ items: [] }));
        }
        if (url === '/api/operations/teams?limit=100') {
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

    const first = render(
      <MemoryRouter initialEntries={['/operations/work-items/wi_evidence']}>
        <Routes>
          <Route
            path="/operations/work-items/:workItemId"
            element={<WorkItemDetailPage />}
          />
        </Routes>
      </MemoryRouter>,
    );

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
    const completeButton = screen.getByRole('button', {
      name: 'Complete work item',
    });
    expect(completeButton).toBeDisabled();
    first.unmount();

    // A ready item can complete from the detail page.
    completed = false;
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
            reply({
              ...baseItem,
              readyForCompletion: true,
              completionBlockers: [],
              status: completed ? 'done' : 'in_progress',
              version: completed ? 2 : 1,
            }),
          );
        }
        if (url === '/api/operations/work-items/wi_evidence/complete') {
          completed = true;
          return Promise.resolve(reply({ ...baseItem, status: 'done', version: 2 }));
        }
        if (url === '/api/operations/work-items/wi_evidence/decisions') {
          return Promise.resolve(reply({ items: [] }));
        }
        if (url === '/api/operations/queues?limit=100' || url === '/api/operations/teams?limit=100') {
          return Promise.resolve(reply({ items: [] }));
        }
        if (url === '/api/operations/work-items/wi_evidence/runs') {
          return Promise.resolve(reply({ items: [], requests: [], asOf: '2026-12-22T09:00:00Z' }));
        }
        if (url === '/api/operations/work-items/wi_evidence/evidence') {
          return Promise.resolve(reply({ items: [], asOf: '2026-12-22T09:00:00Z' }));
        }
        if (url === '/api/operations/work-items/wi_evidence/timeline') {
          return Promise.resolve(reply({ items: [] }));
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      }),
    );
    render(
      <MemoryRouter initialEntries={['/operations/work-items/wi_evidence']}>
        <Routes>
          <Route
            path="/operations/work-items/:workItemId"
            element={<WorkItemDetailPage />}
          />
        </Routes>
      </MemoryRouter>,
    );
    const readyButton = await screen.findByRole('button', {
      name: 'Complete work item',
    });
    expect(readyButton).toBeEnabled();
    await userEvent.click(readyButton);
    await waitFor(() => expect(completed).toBe(true));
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

  it('updates the organization time zone and creates a calendar when permitted', async () => {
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

    render(
      <MemoryRouter>
        <OperationsCalendarsPage />
      </MemoryRouter>,
    );

    const timeZoneInput = await screen.findByPlaceholderText('UTC');
    await userEvent.type(timeZoneInput, 'America/New_York');
    await userEvent.click(screen.getByRole('button', { name: 'Save time zone' }));
    expect(
      await screen.findByText('Organization time zone updated.'),
    ).toBeInTheDocument();

    await userEvent.type(screen.getByLabelText('Name'), 'Support hours');
    await userEvent.click(screen.getByRole('button', { name: 'Create calendar' }));
    expect(await screen.findByText(/Support hours/)).toBeInTheDocument();
    expect(calendarPosts).toHaveLength(1);
    expect(calendarPosts[0].name).toBe('Support hours');
    expect(calendarPosts[0].timeZone).toBe('UTC');
    expect(calendarPosts[0].weeklyWindows).toHaveLength(5);
    expect(calendarPosts[0].closures).toEqual([]);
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
  });
});
