import { request } from '../http';

import { post, queryString, queuePath, workItemPath } from './shared';

import type {
  ArtifactEvidenceResponse,
  OperationsTimelineEntry,
  WorkItemDecision,
} from './operations';

import type { DefinitionSummary, RecordTypeDefinition } from './definitions';

export type WorkItem = {
  workItemId: string;
  organizationId: string;
  operationId?: string | null;
  queueId?: string | null;
  kind: string;
  title: string;
  description?: string | null;
  status: string;
  priority: string;
  assigneeType?: string | null;
  assigneeId?: string | null;
  dueAt?: string | null;
  completionCriteria?: string[];
  dependsOnWorkItemIds?: string[];
  blockedReasonCode?: string | null;
  cancellationReasonCode?: string | null;
  readyForCompletion: boolean;
  completionBlockers: string[];
  version: number;
  createdAt: string;
  updatedAt: string;
  completedAt?: string | null;
  cancelledAt?: string | null;
};

export type LinkedRunState = {
  linkId: string;
  operationId?: string | null;
  sourceType: string;
  sourceId: string;
  runId: string;
  relation: string;
  projectId?: string | null;
  status?: string | null;
  waitingStepId?: string | null;
  lastSequence: number;
  observedAt?: string | null;
  observed: boolean;
};

export type OutboxRunRequest = {
  outboxId: string;
  organizationId: string;
  sourceType: string;
  sourceId: string;
  operationId?: string | null;
  workItemId?: string | null;
  projectId: string;
  workflowId: string;
  workflowVersion: string;
  requestKey: string;
  status: string;
  attempts: number;
  nextAttemptAt: string;
  lastError?: string | null;
  runId?: string | null;
  createdAt: string;
  updatedAt: string;
  dispatchedAt?: string | null;
  reused: boolean;
};

export type LinkedRunsResponse = {
  items: LinkedRunState[];
  requests: OutboxRunRequest[];
  asOf: string;
};

export type Queue = {
  queueId: string;
  organizationId: string;
  name: string;
  description?: string | null;
  status: string;
  memberUserIds: string[];
  createdAt: string;
  updatedAt: string;
  disabledAt?: string | null;
};

export type Party = {
  partyId: string;
  organizationId: string;
  displayName: string;
  kind: string;
  contactReference?: string | null;
  linkedRecordId?: string | null;
  createdAt: string;
  updatedAt: string;
};

export type Team = {
  teamId: string;
  organizationId: string;
  name: string;
  description?: string | null;
  status: string;
  memberUserIds: string[];
  createdAt: string;
  updatedAt: string;
  disabledAt?: string | null;
};

export const workItemsApi = {
  workItems: (filters?: {
    operationId?: string;
    queueId?: string;
    status?: string;
    dueBefore?: string;
  }) =>
    request<{ items: WorkItem[] }>(
      `/api/operations/work-items${queryString({ ...filters, limit: 100 })}`,
    ),

  workItem: (workItemId: string) =>
    request<WorkItem>(workItemPath(workItemId)),

  createWorkItem: (body: {
    kind: string;
    title: string;
    description?: string;
    priority?: string;
    operationId?: string;
    queueId?: string;
    dueAt?: string;
  }) => post<WorkItem>('/api/operations/work-items', body, 'work-item'),

  assignWorkItem: (
    workItemId: string,
    body: { assigneeType: string; assigneeId: string; expectedVersion?: number },
  ) =>
    post<WorkItem>(
      `${workItemPath(workItemId)}/assign`,
      body,
      'work-item-assign',
    ),

  reassignWorkItem: (
    workItemId: string,
    body: { assigneeType: string; assigneeId: string; expectedVersion?: number },
  ) =>
    post<WorkItem>(
      `${workItemPath(workItemId)}/reassign`,
      body,
      'work-item-reassign',
    ),

  transitionWorkItem: (
    workItemId: string,
    body: {
      status: string;
      blockedReasonCode?: string;
      expectedVersion?: number;
    },
  ) =>
    post<WorkItem>(
      `${workItemPath(workItemId)}/transition`,
      body,
      'work-item-transition',
    ),

  requestWorkItemDecision: (
    workItemId: string,
    body: { prompt: string; dueAt?: string; expectedVersion?: number },
  ) =>
    post<{ decision: WorkItemDecision; workItem: WorkItem }>(
      `${workItemPath(workItemId)}/decision`,
      body,
      'work-item-decision',
    ),

  recordWorkItemDecision: (
    workItemId: string,
    body: {
      decisionId: string;
      outcome: string;
      note?: string;
      expectedVersion?: number;
    },
  ) =>
    post<{ decision: WorkItemDecision; workItem: WorkItem }>(
      `${workItemPath(workItemId)}/decision`,
      body,
      'work-item-decision-record',
    ),

  workItemDecisions: (workItemId: string) =>
    request<{ items: WorkItemDecision[] }>(
      `${workItemPath(workItemId)}/decisions`,
    ),

  workItemRuns: (workItemId: string) =>
    request<LinkedRunsResponse>(`${workItemPath(workItemId)}/runs`),

  workItemEvidence: (workItemId: string) =>
    request<ArtifactEvidenceResponse>(`${workItemPath(workItemId)}/evidence`),

  workItemTimeline: (workItemId: string) =>
    request<{ items: OperationsTimelineEntry[] }>(
      `${workItemPath(workItemId)}/timeline`,
    ),

  completeWorkItem: (workItemId: string, expectedVersion?: number) =>
    post<WorkItem>(
      `${workItemPath(workItemId)}/complete`,
      { expectedVersion },
      'work-item-complete',
    ),

  cancelWorkItem: (
    workItemId: string,
    body: { reasonCode?: string; expectedVersion?: number } = {},
  ) =>
    post<WorkItem>(
      `${workItemPath(workItemId)}/cancel`,
      body,
      'work-item-cancel',
    ),

  queues: () => request<{ items: Queue[] }>('/api/operations/queues?limit=100'),

  queue: (queueId: string) => request<Queue>(queuePath(queueId)),

  createQueue: (body: { name: string; description?: string }) =>
    post<Queue>('/api/operations/queues', body, 'queue'),

  teams: () => request<{ items: Team[] }>('/api/operations/teams?limit=100'),

  createTeam: (body: { name: string; description?: string }) =>
    post<Team>('/api/operations/teams', body, 'team'),

  operationTypes: (state = 'published') =>
    request<{ items: DefinitionSummary[] }>(
      `/api/operations/operation-types?state=${encodeURIComponent(state)}`,
    ),

  recordTypes: (state = 'published') =>
    request<{ items: DefinitionSummary[] }>(
      `/api/operations/record-types?state=${encodeURIComponent(state)}`,
    ),

  recordType: (typeKey: string, version?: number) =>
    request<RecordTypeDefinition>(
      `/api/operations/record-types/${encodeURIComponent(typeKey)}${queryString({ version })}`,
    ),
};
