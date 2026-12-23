import { request, requestDetailed } from './http';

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

export type OrganizationTimeZone = {
  organizationId: string;
  timeZone: string;
  updatedAt?: string | null;
  updatedByUserId?: string | null;
};

export type CalendarTimeWindow = {
  start: string;
  end: string;
};

export type CalendarWeeklyWindow = {
  dayOfWeek: string;
  start: string;
  end: string;
};

export type CalendarDateOverride = {
  date: string;
  windows: CalendarTimeWindow[];
  reasonCode?: string | null;
};

export type CalendarDatedException = {
  date: string;
  windows: CalendarTimeWindow[];
  reasonCode?: string | null;
};

export type CalendarClosure = {
  startDate: string;
  endDate: string;
  reasonCode?: string | null;
};

export type Calendar = {
  calendarId: string;
  organizationId: string;
  name: string;
  description?: string | null;
  timeZone: string;
  weeklyWindows: CalendarWeeklyWindow[];
  dateOverrides: CalendarDateOverride[];
  datedExceptions: CalendarDatedException[];
  closures: CalendarClosure[];
  version: number;
  createdAt: string;
  updatedAt: string;
};

export type CalendarWriteRequest = {
  name?: string;
  description?: string | null;
  timeZone?: string;
  weeklyWindows?: CalendarWeeklyWindow[];
  dateOverrides?: CalendarDateOverride[];
  datedExceptions?: CalendarDatedException[];
  closures?: CalendarClosure[];
};

export type ResourceType = {
  resourceTypeId: string;
  organizationId: string;
  key: string;
  name: string;
  description?: string | null;
  capacityShape: string;
  maxCapacity: number;
  defaultCapacity: number;
  allowSameOperationOverlap: boolean;
  defaultSetupBufferSeconds: number;
  defaultTeardownBufferSeconds: number;
  defaultMinGapSeconds: number;
  version: number;
  createdAt: string;
  updatedAt: string;
};

export type ResourceTypeWriteRequest = {
  key?: string;
  name?: string;
  description?: string | null;
  capacityShape?: string;
  maxCapacity?: number;
  defaultCapacity?: number;
  allowSameOperationOverlap?: boolean;
  defaultSetupBufferSeconds?: number;
  defaultTeardownBufferSeconds?: number;
  defaultMinGapSeconds?: number;
};

export type ResourceException = {
  startsAt: string;
  endsAt: string;
  reasonCode: string;
};

export type Resource = {
  resourceId: string;
  organizationId: string;
  resourceTypeId: string;
  resourceTypeKey: string;
  name: string;
  description?: string | null;
  status: string;
  capacityShape: string;
  timeZone: string;
  calendarId?: string | null;
  referenceType?: string | null;
  referenceId?: string | null;
  capacity: number;
  location?: string | null;
  weeklyWindows: CalendarWeeklyWindow[];
  exceptions: ResourceException[];
  setupBufferSeconds: number;
  teardownBufferSeconds: number;
  minGapSeconds: number;
  allowSameOperationOverlap: boolean;
  version: number;
  createdAt: string;
  updatedAt: string;
};

export type ResourceWriteRequest = {
  resourceTypeId?: string;
  name?: string;
  description?: string | null;
  status?: string;
  timeZone?: string;
  calendarId?: string | null;
  referenceType?: string | null;
  referenceId?: string | null;
  capacity?: number;
  location?: string | null;
  weeklyWindows?: CalendarWeeklyWindow[];
  exceptions?: ResourceException[];
  setupBufferSeconds?: number;
  teardownBufferSeconds?: number;
  minGapSeconds?: number;
};

export type ResourceAvailabilityWindow = {
  startAt: string;
  endAt: string;
  remainingCapacity: number;
};

export type ResourceBlockingReservation = {
  reservationId: string;
  reservationSetId: string;
  resourceId: string;
  status: string;
  quantity: number;
  startAt: string;
  endAt: string;
  blockedStartAt: string;
  blockedEndAt: string;
  holdExpiresAt?: string | null;
};

export type ResourceAvailability = {
  resourceId: string;
  resourceTypeId: string;
  capacityShape: string;
  timeZone: string;
  from: string;
  to: string;
  asOf: string;
  capacity: number;
  windows: ResourceAvailabilityWindow[];
  conflicts: ResourceBlockingReservation[];
  exceptions: ResourceException[];
};

export type ResourceAlternative = {
  resourceId: string;
  startAt: string;
  endAt: string;
  quantity: number;
  remainingCapacity: number;
};

export type ResourceAlternatives = {
  resourceId: string;
  from: string;
  to: string;
  asOf: string;
  quantity: number;
  alternatives: ResourceAlternative[];
};

export type ReservationItem = {
  reservationId: string;
  organizationId: string;
  reservationSetId: string;
  resourceId: string;
  resourceTypeId: string;
  operationId?: string | null;
  commitmentId?: string | null;
  workItemId?: string | null;
  quantity: number;
  startAt: string;
  endAt: string;
  blockedStartAt: string;
  blockedEndAt: string;
  status: string;
  version: number;
  holdExpiresAt?: string | null;
  setupBufferSeconds: number;
  teardownBufferSeconds: number;
  minGapSeconds: number;
  createdAt: string;
  updatedAt: string;
};

export type ReservationSet = {
  reservationSetId: string;
  organizationId: string;
  status: string;
  version: number;
  operationId?: string | null;
  commitmentId?: string | null;
  workItemId?: string | null;
  holdExpiresAt?: string | null;
  createdAt: string;
  updatedAt: string;
  cancelledAt?: string | null;
  fulfilledAt?: string | null;
  noShowAt?: string | null;
  items: ReservationItem[];
};

export type ReservationWriteRequest = {
  resourceId?: string;
  startAt: string;
  endAt: string;
  quantity?: number;
  items?: Array<{
    resourceId: string;
    startAt?: string;
    endAt?: string;
    quantity?: number;
  }>;
  operationId?: string;
  commitmentId?: string;
  workItemId?: string;
  holdMinutes?: number;
};

export type CommitmentRiskPolicy = {
  organizationId: string;
  operationTypeKey?: string | null;
  atRiskLeadSeconds: number;
  requireIncompleteWork: boolean;
  updatedAt: string;
};

export type CommitmentRiskPolicyView = {
  defaultPolicy: CommitmentRiskPolicy;
  operationTypePolicies: CommitmentRiskPolicy[];
};

export type CommitmentRiskItem = {
  commitment: Commitment;
  operationTypeKey: string;
  riskStatus: string;
  reasonCode: string;
  effectiveDueAt?: string | null;
  referenceAt?: string | null;
  breachAt?: string | null;
  breachedAt?: string | null;
};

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

export type IntegrationConnection = {
  organizationId: string;
  connectionId: string;
  name: string;
  adapterKind: string;
  status: string;
  secretReference: string;
  configJson: string;
  version: number;
  createdAt: string;
  updatedAt: string;
};

export type IntegrationGrant = {
  organizationId: string;
  grantId: string;
  connectionId: string;
  granteeType: string;
  granteeId: string;
  operationsJson: string;
  status: string;
  version: number;
  createdAt: string;
  updatedAt: string;
};

export type IntegrationEndpoint = {
  organizationId: string;
  endpointId: string;
  connectionId: string;
  name: string;
  mappingType: string;
  mappingConfigJson: string;
  status: string;
  maxBodyBytes: number;
  rateLimitPerMinute: number;
  replayWindowSeconds: number;
  version: number;
  createdAt: string;
  updatedAt: string;
};

export type IntegrationReceipt = {
  organizationId: string;
  receiptId: string;
  endpointId: string;
  connectionId: string;
  providerEventId?: string | null;
  status: string;
  reasonCode?: string | null;
  dedupeKey?: string | null;
  payloadHash?: string | null;
  payloadBytes: number;
  receivedAt: string;
};

export type IntegrationAction = {
  organizationId: string;
  actionId: string;
  connectionId: string;
  operation: string;
  ruleId?: string | null;
  sourceEventId?: string | null;
  sourceType: string;
  sourceId: string;
  targetJson: string;
  requestJson: string;
  idempotencyKey: string;
  status: string;
  attempts: number;
  timeoutSeconds: number;
  leaseOwner?: string | null;
  leaseExpiresAt?: string | null;
  nextAttemptAt?: string | null;
  lastErrorCode?: string | null;
  lastError?: string | null;
  externalId?: string | null;
  externalFreshnessAt?: string | null;
  responseJson?: string | null;
  exceptionWorkItemId?: string | null;
  createdAt: string;
  updatedAt: string;
  completedAt?: string | null;
};

export type IntegrationException = {
  organizationId: string;
  exceptionId: string;
  actionId: string;
  connectionId: string;
  workItemId: string;
  status: string;
  reasonCode: string;
  detail: string;
  resolutionNote?: string | null;
  createdAt: string;
  updatedAt: string;
  resolvedAt?: string | null;
};

export type IntegrationOverview = {
  connections: IntegrationConnection[];
  grants: IntegrationGrant[];
  endpoints: IntegrationEndpoint[];
  actions: IntegrationAction[];
  exceptions: IntegrationException[];
  receipts: IntegrationReceipt[];
  asOf: string;
};

export type IntegrationConnectionWriteRequest = {
  name?: string;
  adapterKind?: string;
  secretReference?: string;
  status?: string;
  config?: Record<string, string>;
};

export type IntegrationGrantWriteRequest = {
  granteeType?: string;
  granteeId?: string;
  operations?: string[];
  status?: string;
};

export type IntegrationEndpointWriteRequest = {
  connectionId?: string;
  name?: string;
  mappingType?: string;
  mappingConfig?: Record<string, string>;
  status?: string;
  maxBodyBytes?: number;
  rateLimitPerMinute?: number;
  replayWindowSeconds?: number;
};

export type IntegrationActionEnqueueRequest = {
  connectionId: string;
  operation: string;
  ruleId?: string;
  idempotencyKey: string;
  payload?: Record<string, unknown>;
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

export type ReportAgingRow = {
  bucket: string;
  openWorkItems: number;
  overdueWorkItems: number;
};

export type ReportQueueRow = {
  queueId: string;
  name: string;
  openWorkItems: number;
  overdueWorkItems: number;
  waitingDecisions: number;
};

export type OperationsReportSummary = {
  asOf: string;
  timeZone: string;
  counts: OperationsCounts;
  aging: ReportAgingRow[];
  byQueue: ReportQueueRow[];
};

export type SavedViewType =
  | 'today'
  | 'overdue'
  | 'work_items'
  | 'queues'
  | 'operations'
  | 'commitments'
  | 'resources'
  | 'reservations'
  | 'events';

export type SavedView = {
  viewId: string;
  organizationId: string;
  ownerUserId: string;
  name: string;
  viewType: SavedViewType | string;
  filters: Record<string, unknown>;
  display: Record<string, unknown>;
  shared: boolean;
  version: number;
  createdAt: string;
  updatedAt: string;
};

export type SavedViewWriteRequest = {
  name?: string;
  viewType?: SavedViewType | string;
  filters?: Record<string, unknown>;
  display?: Record<string, unknown>;
  shared?: boolean;
};

export type ExportDataset =
  | 'operations'
  | 'work_items'
  | 'commitments'
  | 'reservations'
  | 'resources'
  | 'events';

export type ExportFormat = 'json' | 'csv';

export type OperationsExportResult = {
  dataset: string;
  format: string;
  asOf: string;
  from?: string | null;
  to?: string | null;
  limit: number;
  truncated: boolean;
  columns: string[];
  rows: Array<Record<string, unknown>>;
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

export type DefinitionSummary = {
  organizationId: string;
  definitionKind: string;
  typeKey: string;
  version: number;
  label: string;
  description?: string | null;
  state: string;
  createdAt: string;
  updatedAt: string;
  publishedAt?: string | null;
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

export type OperationsFieldItems = {
  type: string;
  enumValues?: string[] | null;
};

export type OperationsFieldDefinition = {
  name: string;
  type: string;
  required?: boolean;
  searchable?: boolean;
  sensitivity?: string | null;
  items?: OperationsFieldItems | null;
  enumValues?: string[] | null;
  minLength?: number | null;
  maxLength?: number | null;
  min?: number | null;
  max?: number | null;
  referenceType?: string | null;
  referenceTypeKey?: string | null;
};

export type RecordTypeDefinition = DefinitionSummary & {
  schema: {
    initialState: string;
    states: string[];
    fields: OperationsFieldDefinition[];
  };
};

export type DefinitionSample = {
  sampleKey: string;
  version: string;
  title?: string | null;
};

export type ImportedDefinition = {
  typeKey: string;
  version: number;
  state: string;
  reused: boolean;
};

export type DefinitionImportResult = {
  sampleKey: string;
  version: string;
  operationTypes: ImportedDefinition[];
  recordTypes: ImportedDefinition[];
};

let keySequence = 0;

export function newIdempotencyKey(prefix = 'operations-ui'): string {
  const random =
    typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function'
      ? crypto.randomUUID()
      : `${Date.now().toString(36)}-${(keySequence += 1).toString(36)}`;
  return `${prefix}-${random}`;
}

function post<T>(path: string, body: unknown, prefix: string): Promise<T> {
  return request<T>(path, {
    method: 'POST',
    headers: { 'Idempotency-Key': newIdempotencyKey(prefix) },
    body: JSON.stringify(body ?? {}),
  });
}

function put<T>(path: string, body: unknown, prefix: string): Promise<T> {
  return request<T>(path, {
    method: 'PUT',
    headers: { 'Idempotency-Key': newIdempotencyKey(prefix) },
    body: JSON.stringify(body ?? {}),
  });
}

function queryString(params: Record<string, string | number | undefined | null>) {
  const search = new URLSearchParams();
  for (const [key, value] of Object.entries(params)) {
    if (value !== undefined && value !== null && value !== '') {
      search.set(key, String(value));
    }
  }
  const text = search.toString();
  return text ? `?${text}` : '';
}

const operationPath = (operationId: string) =>
  `/api/operations/${encodeURIComponent(operationId)}`;
const workItemPath = (workItemId: string) =>
  `/api/operations/work-items/${encodeURIComponent(workItemId)}`;
const queuePath = (queueId: string) =>
  `/api/operations/queues/${encodeURIComponent(queueId)}`;
const rulePath = (ruleId: string) =>
  `/api/operations/rules/${encodeURIComponent(ruleId)}`;
const triggerPath = (triggerId: string) =>
  `/api/operations/triggers/${encodeURIComponent(triggerId)}`;
const calendarPath = (calendarId: string) =>
  `/api/operations/calendars/${encodeURIComponent(calendarId)}`;
const resourceTypePath = (resourceTypeId: string) =>
  `/api/operations/resource-types/${encodeURIComponent(resourceTypeId)}`;
const resourcePath = (resourceId: string) =>
  `/api/operations/resources/${encodeURIComponent(resourceId)}`;
const reservationSetPath = (reservationSetId: string) =>
  `/api/operations/reservations/${encodeURIComponent(reservationSetId)}`;

async function reservationCommand(
  reservationSetId: string,
  action: string,
  body: unknown,
): Promise<ReservationSet> {
  const { etag } = await requestDetailed<ReservationSet>(
    reservationSetPath(reservationSetId),
  );
  return request<ReservationSet>(
    `${reservationSetPath(reservationSetId)}/${action}`,
    {
      method: 'POST',
      headers: {
        'Idempotency-Key': newIdempotencyKey(`reservation-${action}`),
        ...(etag ? { 'If-Match': etag } : {}),
      },
      body: JSON.stringify(body ?? {}),
    },
  );
}

export const operationsApi = {
  operationsToday: (asOf?: string) =>
    request<TodayView>(`/api/operations/today${queryString({ asOf })}`),

  operationsOverdue: (asOf?: string) =>
    request<OverdueView>(`/api/operations/overdue${queryString({ asOf })}`),

  atRiskView: (asOf?: string) =>
    request<AtRiskView>(`/api/operations/views/at-risk${queryString({ asOf })}`),

  bottlenecks: (asOf?: string) =>
    request<BottleneckView>(`/api/operations/views/bottlenecks${queryString({ asOf })}`),

  organizationTimeZone: () =>
    request<OrganizationTimeZone>('/api/operations/organization-time-zone'),

  updateOrganizationTimeZone: (timeZone: string) =>
    put<OrganizationTimeZone>(
      '/api/operations/organization-time-zone',
      { timeZone },
      'organization-time-zone',
    ),

  calendars: () => request<{ items: Calendar[] }>('/api/operations/calendars'),

  calendar: (calendarId: string) => request<Calendar>(calendarPath(calendarId)),

  createCalendar: (body: CalendarWriteRequest) =>
    post<Calendar>('/api/operations/calendars', body, 'calendar'),

  updateCalendar: async (calendarId: string, body: CalendarWriteRequest) => {
    const { etag } = await requestDetailed<Calendar>(calendarPath(calendarId));
    return request<Calendar>(calendarPath(calendarId), {
      method: 'PATCH',
      headers: {
        'Idempotency-Key': newIdempotencyKey('calendar'),
        ...(etag ? { 'If-Match': etag } : {}),
      },
      body: JSON.stringify(body),
    });
  },

  deleteCalendar: async (calendarId: string) => {
    const { etag } = await requestDetailed<Calendar>(calendarPath(calendarId));
    return request<{ deleted: boolean; calendarId: string }>(
      calendarPath(calendarId),
      {
        method: 'DELETE',
        headers: {
          'Idempotency-Key': newIdempotencyKey('calendar-delete'),
          ...(etag ? { 'If-Match': etag } : {}),
        },
      },
    );
  },

  riskPolicy: () =>
    request<CommitmentRiskPolicyView>('/api/operations/risk-policy'),

  updateRiskPolicy: (body: {
    operationTypeKey?: string;
    atRiskLeadSeconds: number;
    requireIncompleteWork: boolean;
  }) => put<CommitmentRiskPolicy>('/api/operations/risk-policy', body, 'risk-policy'),

  resourceTypes: () =>
    request<{ items: ResourceType[] }>('/api/operations/resource-types'),

  resourceType: (resourceTypeId: string) =>
    request<ResourceType>(resourceTypePath(resourceTypeId)),

  createResourceType: (body: ResourceTypeWriteRequest) =>
    post<ResourceType>('/api/operations/resource-types', body, 'resource-type'),

  updateResourceType: async (
    resourceTypeId: string,
    body: ResourceTypeWriteRequest,
  ) => {
    const { etag } = await requestDetailed<ResourceType>(
      resourceTypePath(resourceTypeId),
    );
    return request<ResourceType>(resourceTypePath(resourceTypeId), {
      method: 'PATCH',
      headers: {
        'Idempotency-Key': newIdempotencyKey('resource-type'),
        ...(etag ? { 'If-Match': etag } : {}),
      },
      body: JSON.stringify(body),
    });
  },

  deleteResourceType: async (resourceTypeId: string) => {
    const { etag } = await requestDetailed<ResourceType>(
      resourceTypePath(resourceTypeId),
    );
    return request<{ deleted: boolean; resourceTypeId: string }>(
      resourceTypePath(resourceTypeId),
      {
        method: 'DELETE',
        headers: {
          'Idempotency-Key': newIdempotencyKey('resource-type-delete'),
          ...(etag ? { 'If-Match': etag } : {}),
        },
      },
    );
  },

  resources: (filters?: { status?: string }) =>
    request<{ items: Resource[] }>(
      `/api/operations/resources${queryString(filters ?? {})}`,
    ),

  resource: (resourceId: string) => request<Resource>(resourcePath(resourceId)),

  createResource: (body: ResourceWriteRequest) =>
    post<Resource>('/api/operations/resources', body, 'resource'),

  updateResource: async (resourceId: string, body: ResourceWriteRequest) => {
    const { etag } = await requestDetailed<Resource>(resourcePath(resourceId));
    return request<Resource>(resourcePath(resourceId), {
      method: 'PATCH',
      headers: {
        'Idempotency-Key': newIdempotencyKey('resource'),
        ...(etag ? { 'If-Match': etag } : {}),
      },
      body: JSON.stringify(body),
    });
  },

  deleteResource: async (resourceId: string) => {
    const { etag } = await requestDetailed<Resource>(resourcePath(resourceId));
    return request<{ deleted: boolean; resourceId: string }>(
      resourcePath(resourceId),
      {
        method: 'DELETE',
        headers: {
          'Idempotency-Key': newIdempotencyKey('resource-delete'),
          ...(etag ? { 'If-Match': etag } : {}),
        },
      },
    );
  },

  resourceAvailability: (
    resourceId: string,
    params: { from: string; to: string; asOf?: string },
  ) =>
    request<ResourceAvailability>(
      `${resourcePath(resourceId)}/availability${queryString(params)}`,
    ),

  resourceAlternatives: (
    resourceId: string,
    params: {
      from: string;
      to: string;
      quantity: number;
      limit?: number;
      asOf?: string;
    },
  ) =>
    request<ResourceAlternatives>(
      `${resourcePath(resourceId)}/alternatives${queryString(params)}`,
    ),

  reservations: (filters?: {
    resourceId?: string;
    from?: string;
    to?: string;
    asOf?: string;
    status?: string;
    limit?: number;
  }) =>
    request<{ items: ReservationSet[] }>(
      `/api/operations/reservations${queryString(filters ?? {})}`,
    ),

  reservationSet: (reservationSetId: string) =>
    request<ReservationSet>(reservationSetPath(reservationSetId)),

  holdReservation: (body: ReservationWriteRequest) =>
    post<ReservationSet>('/api/operations/reservations', body, 'reservation'),

  confirmReservation: (reservationSetId: string) =>
    reservationCommand(reservationSetId, 'confirm', {}),

  moveReservation: (
    reservationSetId: string,
    body: { startAt: string; endAt: string; holdMinutes?: number },
  ) => reservationCommand(reservationSetId, 'move', body),

  cancelReservation: (reservationSetId: string, reasonCode?: string) =>
    reservationCommand(
      reservationSetId,
      'cancel',
      reasonCode ? { reasonCode } : {},
    ),

  fulfillReservation: (reservationSetId: string) =>
    reservationCommand(reservationSetId, 'fulfill', {}),

  markReservationNoShow: (reservationSetId: string) =>
    reservationCommand(reservationSetId, 'mark-no-show', {}),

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

  rules: () => request<{ items: RuleSummary[] }>('/api/operations/rules'),

  rule: (ruleId: string, version?: number) =>
    request<Rule>(`${rulePath(ruleId)}${queryString({ version })}`),

  triggers: () => request<{ items: RuleTrigger[] }>('/api/operations/triggers'),

  ruleRuns: (filters?: { ruleId?: string; status?: string; limit?: number }) =>
    request<{ items: RuleRun[] }>(
      `/api/operations/rule-runs${queryString({ limit: 50, ...filters })}`,
    ),

  failures: () => request<OperationsFailures>('/api/operations/failures'),

  integrations: () =>
    request<IntegrationOverview>('/api/operations/integrations'),

  createIntegrationConnection: (body: IntegrationConnectionWriteRequest) =>
    post<IntegrationConnection>(
      '/api/operations/integrations/connections',
      body,
      'integration-connection',
    ),

  updateIntegrationConnection: async (
    connectionId: string,
    body: IntegrationConnectionWriteRequest,
  ) => {
    const { etag } = await requestDetailed<{
      connection: IntegrationConnection;
      grants: IntegrationGrant[];
    }>(`/api/operations/integrations/connections/${encodeURIComponent(connectionId)}`);
    return request<IntegrationConnection>(
      `/api/operations/integrations/connections/${encodeURIComponent(connectionId)}`,
      {
        method: 'PATCH',
        headers: {
          'Idempotency-Key': newIdempotencyKey('integration-connection'),
          ...(etag ? { 'If-Match': etag } : {}),
        },
        body: JSON.stringify(body),
      },
    );
  },

  createIntegrationGrant: (connectionId: string, body: IntegrationGrantWriteRequest) =>
    post<IntegrationGrant>(
      `/api/operations/integrations/connections/${encodeURIComponent(connectionId)}/grants`,
      body,
      'integration-grant',
    ),

  updateIntegrationGrant: (grantId: string, body: IntegrationGrantWriteRequest) =>
    request<IntegrationGrant>(
      `/api/operations/integrations/grants/${encodeURIComponent(grantId)}`,
      {
        method: 'PATCH',
        headers: { 'Idempotency-Key': newIdempotencyKey('integration-grant') },
        body: JSON.stringify(body),
      },
    ),

  createIntegrationEndpoint: (body: IntegrationEndpointWriteRequest) =>
    post<IntegrationEndpoint>(
      '/api/operations/integrations/endpoints',
      body,
      'integration-endpoint',
    ),

  updateIntegrationEndpoint: (endpointId: string, body: IntegrationEndpointWriteRequest) =>
    request<IntegrationEndpoint>(
      `/api/operations/integrations/endpoints/${encodeURIComponent(endpointId)}`,
      {
        method: 'PATCH',
        headers: { 'Idempotency-Key': newIdempotencyKey('integration-endpoint') },
        body: JSON.stringify(body),
      },
    ),

  enqueueIntegrationAction: (body: IntegrationActionEnqueueRequest) => {
    const key = newIdempotencyKey('integration-action');
    return request<IntegrationAction>('/api/operations/integrations/actions', {
      method: 'POST',
      headers: { 'Idempotency-Key': key },
      body: JSON.stringify({ ...body, idempotencyKey: body.idempotencyKey || key }),
    });
  },

  retryIntegrationAction: (actionId: string) =>
    request<IntegrationAction>(
      `/api/operations/integrations/actions/${encodeURIComponent(actionId)}/retry`,
      {
        method: 'POST',
        headers: { 'Idempotency-Key': newIdempotencyKey('integration-action-retry') },
        body: JSON.stringify({}),
      },
    ),

  resolveIntegrationException: (exceptionId: string, resolutionNote: string) =>
    request<IntegrationException>(
      `/api/operations/integrations/exceptions/${encodeURIComponent(exceptionId)}/resolve`,
      {
        method: 'POST',
        headers: { 'Idempotency-Key': newIdempotencyKey('integration-exception') },
        body: JSON.stringify({ resolutionNote }),
      },
    ),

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

  definitionSamples: () =>
    request<{ samples: DefinitionSample[] }>('/api/operations/definition-samples'),

  importDefinitionSample: (sampleKey: string, version: string) =>
    post<DefinitionImportResult>(
      '/api/operations/definition-samples/import',
      { sampleKey, version },
      'definition-sample',
    ),

  operationsHome: (asOf?: string) =>
    request<OperationsHome>(`/api/operations/home${queryString({ asOf })}`),

  relatedOperations: (targetType: 'run' | 'artifact' | 'project', targetId: string) =>
    request<{ items: RelatedOperation[] }>(
      `/api/operations/related${queryString({ targetType, targetId })}`,
    ),

  reportSummary: (asOf?: string) =>
    request<OperationsReportSummary>(
      `/api/operations/reports/summary${queryString({ asOf })}`,
    ),

  savedViews: (viewType?: string) =>
    request<{ items: SavedView[] }>(
      `/api/operations/saved-views${queryString({ viewType })}`,
    ),

  savedView: (viewId: string) =>
    request<SavedView>(`/api/operations/saved-views/${encodeURIComponent(viewId)}`),

  createSavedView: (body: SavedViewWriteRequest) =>
    post<SavedView>('/api/operations/saved-views', body, 'saved-view'),

  updateSavedView: async (viewId: string, body: SavedViewWriteRequest) => {
    const { etag } = await requestDetailed<SavedView>(
      `/api/operations/saved-views/${encodeURIComponent(viewId)}`,
    );
    return request<SavedView>(
      `/api/operations/saved-views/${encodeURIComponent(viewId)}`,
      {
        method: 'PATCH',
        headers: {
          'Idempotency-Key': newIdempotencyKey('saved-view'),
          ...(etag ? { 'If-Match': etag } : {}),
        },
        body: JSON.stringify(body),
      },
    );
  },

  deleteSavedView: async (viewId: string) => {
    const { etag } = await requestDetailed<SavedView>(
      `/api/operations/saved-views/${encodeURIComponent(viewId)}`,
    );
    return request<null>(
      `/api/operations/saved-views/${encodeURIComponent(viewId)}`,
      {
        method: 'DELETE',
        headers: {
          'Idempotency-Key': newIdempotencyKey('saved-view-delete'),
          ...(etag ? { 'If-Match': etag } : {}),
        },
      },
    );
  },

  exportOperations: (params: {
    dataset: ExportDataset;
    format: ExportFormat;
    from?: string;
    to?: string;
    limit?: number;
  }) =>
    request<OperationsExportResult | string>(
      `/api/operations/export${queryString(params)}`,
    ),
};
