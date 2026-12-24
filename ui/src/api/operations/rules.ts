import { request, requestDetailed } from '../http';

import { newIdempotencyKey, post, queryString, rulePath, triggerPath } from './shared';

import type { OutboxRunRequest } from './workItems';

export type RuleCondition = {
  path: string;
  operator: string;
  value?: unknown;
  valuePath?: string | null;
};

export type RuleAction = {
  kind: string;
  target?: Record<string, unknown> | null;
  fields?: Record<string, unknown> | null;
  inputs?: Record<string, unknown> | null;
};

export type RuleTriggerDefinition = {
  kind: string;
  eventType?: string | null;
  source?: string | null;
  subjectType?: string | null;
  fixedAt?: string | null;
  intervalSeconds?: number | null;
  daysOfWeek?: string[] | null;
  localTime?: string | null;
  timeZone?: string | null;
  reference?: string | null;
  offsetSeconds?: number | null;
  referenceId?: string | null;
};

export type RuleTrigger = {
  triggerId: string;
  organizationId: string;
  ruleId: string;
  ruleVersion: number;
  kind: string;
  enabled: boolean;
  definition: RuleTriggerDefinition;
  createdAt: string;
  updatedAt: string;
  status?: string;
  nextDueAt?: string | null;
  lastFiredAt?: string | null;
  catchUpPolicy?: string;
  catchUpLimit?: number;
  retryMaxAttempts?: number;
  retryBaseSeconds?: number;
  attemptCount?: number;
  failureCode?: string | null;
  lastOutcome?: string | null;
  claimedBy?: string | null;
  claimedAt?: string | null;
  lastSkippedCount?: number;
  catchUpRemaining?: number;
};

export type RuleSummary = {
  ruleId: string;
  organizationId: string;
  ownerUserId?: string | null;
  name: string;
  description?: string | null;
  status: string;
  currentVersion: number;
  triggerId: string;
  triggerKind: string;
  automationIdentityId: string;
  createdAt: string;
  updatedAt: string;
};

export type Rule = {
  ruleId: string;
  organizationId: string;
  ownerUserId?: string | null;
  name: string;
  description?: string | null;
  status: string;
  currentVersion: number;
  version: number;
  trigger: RuleTrigger;
  conditions: RuleCondition[];
  actions: RuleAction[];
  automationIdentityId: string;
  catalogueVersion: string;
  versionCreatedAt: string;
  createdAt: string;
  updatedAt: string;
};

export type RuleRunAction = {
  ruleRunActionId: string;
  ruleRunId: string;
  actionIndex: number;
  actionKind: string;
  status: string;
  targetType?: string | null;
  targetId?: string | null;
  resultCode?: string | null;
  resultJson: string;
  createdAt: string;
  updatedAt: string;
};

export type RuleRun = {
  ruleRunId: string;
  organizationId: string;
  ruleId: string;
  ruleVersion: number;
  triggerId?: string | null;
  eventId?: string | null;
  eventSequence?: number | null;
  triggerOrEventKey: string;
  stateReadAt: string;
  status: string;
  outcome?: string | null;
  actionResultsJson: string;
  attemptCount: number;
  failureCode?: string | null;
  automationIdentityId: string;
  claimOwner?: string | null;
  exceptionWorkItemId?: string | null;
  createdAt: string;
  updatedAt: string;
  actions: RuleRunAction[];
};

export type RuleDryRunConditionResult = {
  index: number;
  path: string;
  operator: string;
  matched: boolean;
};

export type RuleDryRunPlannedAction = {
  index: number;
  kind: string;
  target: Record<string, unknown>;
  fields: Record<string, unknown>;
  inputs: Record<string, unknown>;
};

export type RuleDryRunResult = {
  ruleId: string;
  version: number;
  triggerKind: string;
  triggerMatched: boolean;
  matched: boolean;
  conditions: RuleDryRunConditionResult[];
  plannedActions: RuleDryRunPlannedAction[];
};

export type BusinessEvent = {
  sequence: number;
  eventId: string;
  eventType: string;
  subjectType: string;
  subjectId: string;
  source: string;
  correlationId?: string | null;
  payload: Record<string, unknown>;
  occurredAt: string;
  createdAt: string;
};

export type OperationsFailures = {
  failedRuleRuns: RuleRun[];
  failedTriggers: RuleTrigger[];
  failedOutboxRequests: OutboxRunRequest[];
  asOf: string;
};

export const rulesApi = {
  rules: () => request<{ items: RuleSummary[] }>('/api/operations/rules'),

  rule: (ruleId: string, version?: number) =>
    request<Rule>(`${rulePath(ruleId)}${queryString({ version })}`),

  triggers: () => request<{ items: RuleTrigger[] }>('/api/operations/triggers'),

  ruleRuns: (filters?: { ruleId?: string; status?: string; limit?: number }) =>
    request<{ items: RuleRun[] }>(
      `/api/operations/rule-runs${queryString({ limit: 50, ...filters })}`,
    ),

  failures: () => request<OperationsFailures>('/api/operations/failures'),
};

export const ruleEventsApi = {
  businessEvents: (filters?: { type?: string; limit?: number }) =>
    request<{ items: BusinessEvent[]; nextCursor?: string | null }>(
      `/api/operations/events${queryString({ limit: 50, ...filters })}`,
    ),

  setRuleEnabled: async (ruleId: string, enabled: boolean) => {
    const { etag } = await requestDetailed<Rule>(rulePath(ruleId));
    return request<Rule>(
      `${rulePath(ruleId)}/${enabled ? 'enable' : 'disable'}`,
      {
        method: 'POST',
        headers: {
          'Idempotency-Key': newIdempotencyKey(enabled ? 'rule-enable' : 'rule-disable'),
          ...(etag ? { 'If-Match': etag } : {}),
        },
        body: '{}',
      },
    );
  },

  dryRunRule: (
    ruleId: string,
    sampleEvent: {
      eventType: string;
      source?: string;
      subjectType?: string;
      subjectId?: string;
      payload?: Record<string, unknown>;
    },
  ) =>
    request<RuleDryRunResult>(`${rulePath(ruleId)}/test`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ sampleEvent }),
    }),

  retryRuleRun: (ruleRunId: string) =>
    post<RuleRun>(
      `/api/operations/rule-runs/${encodeURIComponent(ruleRunId)}/retry`,
      {},
      'rule-run-retry',
    ),

  retryTrigger: async (triggerId: string) => {
    const { etag } = await requestDetailed<RuleTrigger>(triggerPath(triggerId));
    return request<RuleTrigger>(`${triggerPath(triggerId)}/retry`, {
      method: 'POST',
      headers: {
        'Idempotency-Key': newIdempotencyKey('trigger-retry'),
        ...(etag ? { 'If-Match': etag } : {}),
      },
      body: '{}',
    });
  },
};
