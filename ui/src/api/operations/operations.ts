import { request } from '../http';

import { operationPath, post, queryString } from './shared';

import type { LinkedRunsResponse, Party } from './workItems';

export type OperationsTimelineLink = {
  type: string;
  id: string;
  relation?: string | null;
  version?: number | null;
};

export type OperationsTimelineEntry = {
  sequence: number;
  timelineId: string;
  operationId?: string | null;
  entityType: string;
  entityId: string;
  eventType: string;
  actorType: string;
  actorId?: string | null;
  correlationId?: string | null;
  summaryCode: string;
  metadata: Record<string, unknown>;
  links: OperationsTimelineLink[];
  occurredAt: string;
};

export type OperationsTimelinePage = {
  items: OperationsTimelineEntry[];
  nextCursor?: string | null;
};

export type Operation = {
  operationId: string;
  organizationId: string;
  operationTypeKey: string;
  operationTypeVersion: number;
  title: string;
  description?: string | null;
  state: string;
  priority: string;
  coordinatorUserId?: string | null;
  partyId?: string | null;
  fields: Record<string, unknown>;
  outcomeCode?: string | null;
  cancellationReasonCode?: string | null;
  createdAt: string;
  updatedAt: string;
  closedAt?: string | null;
  cancelledAt?: string | null;
};

export type OperationRecordRelation = {
  relation: string;
  targetType: string;
  targetId: string;
  targetTypeKey?: string | null;
};

export type OperationRecord = {
  recordId: string;
  organizationId: string;
  operationId: string;
  recordTypeKey: string;
  recordTypeVersion: number;
  state: string;
  data: Record<string, unknown>;
  ownerUserId?: string | null;
  relations: OperationRecordRelation[];
  createdAt: string;
  updatedAt: string;
};

export type OperationLink = {
  organizationId: string;
  linkId: string;
  operationId: string;
  sourceType: string;
  sourceId: string;
  targetType: string;
  targetId: string;
  relation: string;
  createdByUserId?: string | null;
  createdAt: string;
};

export type Commitment = {
  commitmentId: string;
  organizationId: string;
  operationId: string;
  kind: string;
  title?: string | null;
  dueAt?: string | null;
  serviceWindowStart?: string | null;
  serviceWindowEnd?: string | null;
  timeZone: string;
  responsiblePartyId?: string | null;
  state: string;
  createdAt: string;
  updatedAt: string;
  calendarId?: string | null;
  deadlineKind?: string;
  deadlineAmount?: number | null;
  deadlineAnchorAt?: string | null;
  effectiveDueAt?: string | null;
  breachedAt?: string | null;
};

export type ArtifactEvidence = {
  linkId: string;
  operationId?: string | null;
  sourceType: string;
  sourceId: string;
  relation: string;
  artifactId: string;
  version?: number | null;
  status: string;
  projectId?: string | null;
  artifactType?: string | null;
  mediaType?: string | null;
  byteLength?: number | null;
  runId?: string | null;
  stepId?: string | null;
  createdAt?: string | null;
  contentUrl?: string | null;
};

export type ArtifactEvidenceResponse = {
  items: ArtifactEvidence[];
  asOf: string;
};

export type WorkItemDecision = {
  decisionId: string;
  organizationId: string;
  workItemId: string;
  operationId?: string | null;
  prompt: string;
  dueAt?: string | null;
  status: string;
  outcome?: string | null;
  note?: string | null;
  deciderUserId?: string | null;
  createdByUserId?: string | null;
  createdAt: string;
  updatedAt: string;
  decidedAt?: string | null;
};

export type DecisionInboxItem = {
  decision: WorkItemDecision;
  workItemTitle: string;
  workItemStatus: string;
};

export const operationsCoreApi = {
  operationDecisions: (filters?: {
    status?: string;
    dueBefore?: string;
    limit?: number;
    offset?: number;
  }) =>
    request<{ items: DecisionInboxItem[] }>(
      `/api/operations/decisions${queryString(filters ?? {})}`,
    ),

  operations: (filters?: { state?: string; operationTypeKey?: string }) =>
    request<{ items: Operation[] }>(
      `/api/operations${queryString({ ...filters, limit: 100 })}`,
    ),

  operation: (operationId: string) =>
    request<Operation>(operationPath(operationId)),

  createOperation: (body: {
    operationTypeKey: string;
    title: string;
    description?: string;
    priority?: string;
    partyId?: string;
    fields?: Record<string, unknown>;
  }) => post<Operation>('/api/operations', body, 'operation'),

  parties: () => request<{ items: Party[] }>('/api/operations/parties'),

  createParty: (body: {
    displayName: string;
    kind: string;
    contactReference?: string;
  }) => post<Party>('/api/operations/parties', body, 'party'),

  operationCommitment: (operationId: string, commitmentId: string) =>
    request<Commitment>(
      `${operationPath(operationId)}/commitments/${encodeURIComponent(commitmentId)}`,
    ),

  fulfillCommitment: (operationId: string, commitmentId: string) =>
    post<Commitment>(
      `${operationPath(operationId)}/commitments/${encodeURIComponent(commitmentId)}/fulfill`,
      {},
      'commitment-fulfill',
    ),

  cancelCommitment: (operationId: string, commitmentId: string) =>
    post<Commitment>(
      `${operationPath(operationId)}/commitments/${encodeURIComponent(commitmentId)}/cancel`,
      {},
      'commitment-cancel',
    ),

  operationRecords: (operationId: string) =>
    request<{ items: OperationRecord[] }>(
      `${operationPath(operationId)}/records?limit=100`,
    ),

  createOperationRecord: (
    operationId: string,
    body: {
      recordTypeKey: string;
      state?: string;
      data: Record<string, unknown>;
    },
  ) =>
    post<OperationRecord>(
      `${operationPath(operationId)}/records`,
      body,
      'operation-record',
    ),

  operationLinks: (operationId: string) =>
    request<{ items: OperationLink[] }>(`${operationPath(operationId)}/links`),

  operationTimeline: (operationId: string, cursor?: string | null) =>
    request<OperationsTimelinePage>(
      `${operationPath(operationId)}/timeline${queryString({
        limit: 50,
        cursor,
      })}`,
    ),

  operationRuns: (operationId: string) =>
    request<LinkedRunsResponse>(`${operationPath(operationId)}/runs`),

  operationEvidence: (operationId: string) =>
    request<ArtifactEvidenceResponse>(`${operationPath(operationId)}/evidence`),

  organizationTimeline: (cursor?: string | null) =>
    request<OperationsTimelinePage>(
      `/api/operations/timeline${queryString({ limit: 50, cursor })}`,
    ),
};
