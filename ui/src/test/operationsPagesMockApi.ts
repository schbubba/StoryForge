import { vi } from 'vitest';
import type {
  DecisionInboxItem,
  Operation,
  OperationRecord,
  OperationsTimelineEntry,
  Party,
  Queue,
  WorkItem,
  WorkItemDecision,
} from '../api/operationsApi';
import { reply } from './reply';
import {
  adminIdentity,
  emptyAtRisk,
  emptyBottlenecks,
  emptyOverdue,
  emptyToday,
  importedPilotDefinitions,
  jsonBody,
  pilotRecordTypeDefinition,
  type PilotState,
} from './operationsPagesFixtures';

export function createPilotFetchMock(state: PilotState) {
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

  return vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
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
      const definitions = importedPilotDefinitions();
      state.operationTypes = definitions.operationTypes;
      state.recordTypes = definitions.recordTypes;
      return Promise.resolve(
        reply({
          sampleKey: body.sampleKey,
          version: body.version,
          operationTypes: [
            {
              typeKey: 'engagement',
              version: 1,
              state: 'published',
              reused: false,
            },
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
      return Promise.resolve(reply(pilotRecordTypeDefinition));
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
      return Promise.resolve(
        reply({ items: [], requests: [], asOf: '2026-12-22T09:00:00Z' }),
      );
    }
    if (/^\/api\/operations\/op_\d+\/evidence$/.test(path)) {
      return Promise.resolve(
        reply({ items: [], asOf: '2026-12-22T09:00:00Z' }),
      );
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
    const workItemMatch =
      /^\/api\/operations\/work-items\/(wi_\d+)(\/.*)?$/.exec(path);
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
            return Promise.resolve(
              reply({ error: 'Decision not found.' }, 404),
            );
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
    if (
      /^\/api\/operations\/queues\/queue_\d+$/.test(path) &&
      method === 'GET'
    ) {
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
  });
}
