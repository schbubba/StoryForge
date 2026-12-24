import type {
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

export const adminIdentity = {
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

export const emptyToday = {
  asOf: '2026-12-22T15:00:00Z',
  timeZone: 'UTC',
  dayStart: '2026-12-22T00:00:00Z',
  dayEnd: '2026-12-23T00:00:00Z',
  dueToday: [],
  dueCommitments: [],
  waitingDecisions: [],
};

export const emptyOverdue = {
  asOf: '2026-12-22T15:00:00Z',
  timeZone: 'UTC',
  workItems: [],
  commitments: [],
  decisions: [],
};

export const emptyAtRisk = {
  asOf: '2026-12-22T15:00:00Z',
  timeZone: 'UTC',
  items: [],
};

export const emptyBottlenecks = {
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

export interface PilotState {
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
}

export function createPilotState(
  overrides: Partial<PilotState> = {},
): PilotState {
  return {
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
    ...overrides,
  };
}

export const pilotRecordTypeDefinition: RecordTypeDefinition = {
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

export function importedPilotDefinitions(): {
  operationTypes: DefinitionSummary[];
  recordTypes: DefinitionSummary[];
} {
  return {
    operationTypes: [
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
    ],
    recordTypes: [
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
    ],
  };
}

export function buildPilotOperation(
  overrides: Partial<Operation> = {},
): Operation {
  return {
    operationId: 'op_1',
    organizationId: 'org_1',
    operationTypeKey: 'engagement',
    operationTypeVersion: 1,
    title: 'Acme engagement',
    description: null,
    state: 'open',
    priority: 'normal',
    coordinatorUserId: null,
    partyId: 'party_1',
    fields: {},
    outcomeCode: null,
    cancellationReasonCode: null,
    createdAt: '2026-12-22T09:00:00Z',
    updatedAt: '2026-12-22T09:00:00Z',
    ...overrides,
  };
}

export function buildPilotRecord(
  overrides: Partial<OperationRecord> = {},
): OperationRecord {
  return {
    recordId: 'rec_1',
    organizationId: 'org_1',
    operationId: 'op_1',
    recordTypeKey: 'engagement_intake',
    recordTypeVersion: 1,
    state: 'draft',
    data: { client_name: 'Acme', urgency: 'normal' },
    ownerUserId: 'user_owner',
    relations: [],
    createdAt: '2026-12-22T09:05:00Z',
    updatedAt: '2026-12-22T09:05:00Z',
    ...overrides,
  };
}


export function buildPilotWorkItem(
  overrides: Partial<WorkItem> = {},
): WorkItem {
  return {
    workItemId: 'wi_1',
    organizationId: 'org_1',
    operationId: 'op_1',
    queueId: 'queue_1',
    kind: 'task',
    title: 'Prepare intake pack',
    description: null,
    status: 'open',
    priority: 'normal',
    assigneeType: null,
    assigneeId: null,
    dueAt: null,
    readyForCompletion: true,
    completionBlockers: [],
    version: 1,
    createdAt: '2026-12-22T09:10:00Z',
    updatedAt: '2026-12-22T09:10:00Z',
    ...overrides,
  };
}

export function buildPilotDecision(
  overrides: Partial<WorkItemDecision> = {},
): WorkItemDecision {
  return {
    decisionId: 'dec_1',
    organizationId: 'org_1',
    workItemId: 'wi_1',
    operationId: 'op_1',
    prompt: 'Approve intake?',
    dueAt: null,
    status: 'open',
    outcome: null,
    note: null,
    deciderUserId: null,
    createdByUserId: 'user_owner',
    createdAt: '2026-12-22T09:13:00Z',
    updatedAt: '2026-12-22T09:13:00Z',
    decidedAt: null,
    ...overrides,
  };
}

export function buildPilotTimelineEntry(
  sequence: number,
  operationId: string,
  eventType: string,
  links: OperationsTimelineEntry['links'] = [
    { type: 'operation', id: operationId },
  ],
): OperationsTimelineEntry {
  return {
    sequence,
    timelineId: `tl_${sequence}`,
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
  };
}

export function jsonBody(init?: RequestInit): Record<string, unknown> {
  if (!init?.body || typeof init.body !== 'string') {
    return {};
  }
  return JSON.parse(init.body) as Record<string, unknown>;
}
