import { request } from '../http';

import { queryString } from './shared';

import type { CommitmentRiskItem } from './calendars';

import type { Commitment, DecisionInboxItem } from './operations';

import type { WorkItem } from './workItems';

export type AtRiskView = {
  asOf: string;
  timeZone: string;
  items: CommitmentRiskItem[];
};

export type QueueBottleneck = {
  queueId: string;
  name: string;
  openItems: number;
  overdueItems: number;
  waitingDecisions: number;
  oldestOpenAgeSeconds: number;
  oldestOpenCreatedAt?: string | null;
};

export type BottleneckView = {
  asOf: string;
  timeZone: string;
  upcomingWindowEnd: string;
  oldestOpenAgeSeconds: number;
  oldestOpenCreatedAt?: string | null;
  openWorkItems: number;
  overdueWorkItems: number;
  upcomingDueWorkItems: number;
  overdueCommitments: number;
  openDecisions: number;
  queues: QueueBottleneck[];
};

export type OperationsCounts = {
  dueToday: number;
  overdueWorkItems: number;
  openWorkItems: number;
  atRiskCommitments: number;
  breachedCommitments: number;
  waitingDecisions: number;
  failedRuleRuns: number;
  failedIntegrationActions: number;
  reservationConflicts: number;
  unclaimedQueueWork: number;
  failedLinkedRuns: number;
};

export type OperationsHome = {
  asOf: string;
  timeZone: string;
  counts: OperationsCounts;
};

export type RelatedOperation = {
  operationId: string;
  title: string;
  state: string;
  relation: string;
  linkId: string;
};

export type TodayView = {
  asOf: string;
  timeZone: string;
  dayStart: string;
  dayEnd: string;
  dueToday: WorkItem[];
  dueCommitments: Commitment[];
  waitingDecisions: DecisionInboxItem[];
};

export type OverdueView = {
  asOf: string;
  timeZone: string;
  workItems: WorkItem[];
  commitments: Commitment[];
  decisions: DecisionInboxItem[];
};

export const viewsApi = {
  operationsToday: (asOf?: string) =>
    request<TodayView>(`/api/operations/today${queryString({ asOf })}`),

  operationsOverdue: (asOf?: string) =>
    request<OverdueView>(`/api/operations/overdue${queryString({ asOf })}`),

  atRiskView: (asOf?: string) =>
    request<AtRiskView>(`/api/operations/views/at-risk${queryString({ asOf })}`),

  bottlenecks: (asOf?: string) =>
    request<BottleneckView>(`/api/operations/views/bottlenecks${queryString({ asOf })}`),
};
