import { viewsApi } from './operations/views';
import { calendarsApi } from './operations/calendars';
import { resourcesApi } from './operations/resources';
import { reservationsApi } from './operations/reservations';
import { operationsCoreApi } from './operations/operations';
import { workItemsApi } from './operations/workItems';
import { rulesApi } from './operations/rules';
import { integrationsApi } from './operations/integrations';
import { ruleEventsApi } from './operations/rules';
import { definitionsApi } from './operations/definitions';
import { reportsApi } from './operations/reports';

export { newIdempotencyKey } from './operations/shared';

export type {
  AtRiskView,
  QueueBottleneck,
  BottleneckView,
  OperationsCounts,
  OperationsHome,
  RelatedOperation,
  TodayView,
  OverdueView,
} from './operations/views';

export type {
  OrganizationTimeZone,
  CalendarTimeWindow,
  CalendarWeeklyWindow,
  CalendarDateOverride,
  CalendarDatedException,
  CalendarClosure,
  Calendar,
  CalendarWriteRequest,
  CommitmentRiskPolicy,
  CommitmentRiskPolicyView,
  CommitmentRiskItem,
} from './operations/calendars';

export type {
  ResourceType,
  ResourceTypeWriteRequest,
  ResourceException,
  Resource,
  ResourceWriteRequest,
  ResourceAvailabilityWindow,
  ResourceBlockingReservation,
  ResourceAvailability,
  ResourceAlternative,
  ResourceAlternatives,
} from './operations/resources';

export type {
  ReservationItem,
  ReservationSet,
  ReservationWriteRequest,
} from './operations/reservations';

export type {
  OperationsTimelineLink,
  OperationsTimelineEntry,
  OperationsTimelinePage,
  Operation,
  OperationRecordRelation,
  OperationRecord,
  OperationLink,
  Commitment,
  ArtifactEvidence,
  ArtifactEvidenceResponse,
  WorkItemDecision,
  DecisionInboxItem,
} from './operations/operations';

export type {
  WorkItem,
  LinkedRunState,
  OutboxRunRequest,
  LinkedRunsResponse,
  Queue,
  Party,
  Team,
} from './operations/workItems';

export type {
  RuleCondition,
  RuleAction,
  RuleTriggerDefinition,
  RuleTrigger,
  RuleSummary,
  Rule,
  RuleRunAction,
  RuleRun,
  RuleDryRunConditionResult,
  RuleDryRunPlannedAction,
  RuleDryRunResult,
  BusinessEvent,
  OperationsFailures,
} from './operations/rules';

export type {
  IntegrationConnection,
  IntegrationGrant,
  IntegrationEndpoint,
  IntegrationReceipt,
  IntegrationAction,
  IntegrationException,
  IntegrationOverview,
  IntegrationConnectionWriteRequest,
  IntegrationGrantWriteRequest,
  IntegrationEndpointWriteRequest,
  IntegrationActionEnqueueRequest,
} from './operations/integrations';

export type {
  DefinitionSummary,
  OperationsFieldItems,
  OperationsFieldDefinition,
  RecordTypeDefinition,
  DefinitionSample,
  ImportedDefinition,
  DefinitionImportResult,
} from './operations/definitions';

export type {
  ReportAgingRow,
  ReportQueueRow,
  OperationsReportSummary,
  SavedViewType,
  SavedView,
  SavedViewWriteRequest,
  ExportDataset,
  ExportFormat,
  OperationsExportResult,
} from './operations/reports';

export const operationsApi = {
  ...viewsApi,
  ...calendarsApi,
  ...resourcesApi,
  ...reservationsApi,
  ...operationsCoreApi,
  ...workItemsApi,
  ...rulesApi,
  ...integrationsApi,
  ...ruleEventsApi,
  ...definitionsApi,
  ...reportsApi,
};
