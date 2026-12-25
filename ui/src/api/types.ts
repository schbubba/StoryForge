import type { components } from './generated/schema';

export type WorkflowSummary = components['schemas']['WorkflowPackageSummary'];
export type WorkflowDetail = components['schemas']['WorkflowPackageDetail'];
export type WorkflowRunSummary = components['schemas']['WorkflowRunSummary'];
export type WorkflowRunDetail = Omit<
  components['schemas']['WorkflowRunDetail'],
  'steps'
> & {
  steps: WorkflowRunStep[];
};
export type WorkflowRunEvent = components['schemas']['WorkflowRunEvent'];
export type DiagnosticSeverity = 'error' | 'warning';
export type DiagnosticEventRecord = {
  occurrenceId?: string | null;
  timestamp?: string | null;
  severity?: DiagnosticSeverity | string | null;
  code?: string | null;
  category?: string | null;
  sourceBoundary?: string | null;
  operation?: string | null;
  message?: string | null;
  traceId?: string | null;
  requestId?: string | null;
  parentOccurrenceId?: string | null;
  runId?: string | null;
  stepId?: string | null;
  attempt?: number | null;
  projectId?: string | null;
  workflowId?: string | null;
  workflowVersion?: string | null;
  providerId?: string | null;
  modelId?: string | null;
  integrationId?: string | null;
  connectionId?: string | null;
  retryable?: boolean | null;
  fingerprint?: string | null;
  fingerprintVersion?: string | null;
  details?: Record<string, unknown> | null;
  exceptionType?: string | null;
};
export type DiagnosticOccurrence = DiagnosticEventRecord & {
  occurrenceId: string;
  timestamp: string;
  severity: DiagnosticSeverity | string;
  code: string;
  category: string;
  sourceBoundary: string;
  operation: string;
  message: string;
  fingerprint: string;
  fingerprintVersion: string;
};
export type DiagnosticOccurrencePage = {
  items: DiagnosticOccurrence[];
  total: number;
  limit: number;
  offset: number;
  runtimeUnavailable?: boolean;
};
export type DiagnosticOccurrenceQuery = {
  since?: string;
  until?: string;
  severity?: string;
  category?: string;
  boundary?: string;
  code?: string;
  operation?: string;
  workflow?: string;
  run?: string;
  step?: string;
  attempt?: number;
  project?: string;
  provider?: string;
  integration?: string;
  connection?: string;
  fingerprint?: string;
  trace?: string;
  limit?: number;
  offset?: number;
};
export type WorkflowRunStep = components['schemas']['WorkflowRunStep'] & {
  diagnosticEvents?: DiagnosticEventRecord[] | null;
};
export type WorkflowRunAttempt = components['schemas']['WorkflowRunAttempt'] & {
  diagnosticEvents?: DiagnosticEventRecord[] | null;
};
export type WorkflowRunSteps = Omit<
  components['schemas']['WorkflowRunSteps'],
  'steps'
> & {
  steps: WorkflowRunAttempt[];
};
export type WorkflowRunArtifact = components['schemas']['WorkflowRunArtifact'];
export type BatchSummary = components['schemas']['BatchSummary'];
export type BatchDetail = components['schemas']['BatchDetail'];
export type BatchItem = Omit<components['schemas']['BatchItem'], 'inputs'> & {
  inputs?: Record<string, unknown> | null;
};
export type BatchCreateRequest = Omit<
  components['schemas']['BatchCreateRequest'],
  'items'
> & {
  items?: BatchItem[];
};
export type Diagnostic = components['schemas']['WorkflowDiagnostic'];
export type StartRunRequest = components['schemas']['WorkflowRunStartRequest'];
export type DecisionRequest = components['schemas']['WorkflowDecisionRequest'];
export type ProjectSummary = components['schemas']['ProjectSummary'];
export type ProjectDetail = components['schemas']['ProjectDetail'];
export type ProjectCreateRequest = components['schemas']['ProjectCreateRequest'];
export type ProjectUpdateRequest = components['schemas']['ProjectUpdateRequest'];
export type ProjectApproval = components['schemas']['ProjectApproval'];
export type UploadResult = components['schemas']['UploadResult'];
export type ProjectWithEtag = {
  project: ProjectDetail;
  etag: string | null;
};
export type ArtifactVersionSummary = components['schemas']['ArtifactVersionSummary'];
export type ArtifactFamily = components['schemas']['ArtifactFamily'];
export type ArtifactList = components['schemas']['ArtifactList'];
export type ArtifactVersionDetail = components['schemas']['ArtifactVersionDetail'];
export type ArtifactDiff = components['schemas']['ArtifactDiff'];
export type ArtifactLink = components['schemas']['ArtifactLink'];
export type ArtifactDecision = components['schemas']['ArtifactDecision'];
export type ArtifactDecisionRequest = components['schemas']['ArtifactDecisionRequest'];
export type ArtifactRating = components['schemas']['ArtifactRating'];
export type ArtifactRatingList = components['schemas']['ArtifactRatingList'];
export type ArtifactRatingRequest = components['schemas']['ArtifactRatingRequest'];
export type ArtifactRevision = components['schemas']['ArtifactRevision'];
export type ArtifactRevisionList = components['schemas']['ArtifactRevisionList'];
export type ArtifactRevisionRequest = components['schemas']['ArtifactRevisionRequest'];
export type ArtifactRevisionDecisionRequest = components['schemas']['ArtifactRevisionDecisionRequest'];
export type QaBlocker = components['schemas']['QaBlocker'];
export type QaSummary = components['schemas']['QaSummary'];
export type QaGate = components['schemas']['QaGate'];
export type QaReport = components['schemas']['QaReport'];
export type QaStatus = components['schemas']['QaStatus'];
export type Readiness = components['schemas']['Readiness'];
export type ReadinessSummary = components['schemas']['ReadinessSummary'];
export type ExportFile = components['schemas']['Export'];
export type HostInfo = components['schemas']['Info'];
export type HostSettings = components['schemas']['HostSettings'];
export type HostSettingsUpdateRequest =
  components['schemas']['HostSettingsUpdateRequest'];
export type ProviderSettings = components['schemas']['ProviderSettings'];
export type ProviderSettingsList =
  components['schemas']['ProviderSettingsList'];
export type ProviderCredentialStatus =
  components['schemas']['ProviderCredentialStatus'];
export type ProviderUpdateRequest =
  components['schemas']['ProviderUpdateRequest'];
export type ProviderVerification =
  components['schemas']['ProviderVerification'];
export type ProviderModel = components['schemas']['ProviderModel'];
export type ProviderModelList =
  components['schemas']['ProviderModelList'];
export type Connection = components['schemas']['Connection'];
export type ConnectionList = components['schemas']['ConnectionList'];
export type ConnectionCreateRequest =
  components['schemas']['ConnectionCreateRequest'];
export type ConnectionUpdateRequest =
  components['schemas']['ConnectionUpdateRequest'];
export type ConnectionCredentialStatus =
  components['schemas']['ConnectionCredentialStatus'];
export type ConnectionVerificationSummary =
  components['schemas']['ConnectionVerificationSummary'];
export type ProjectConnectionGrant =
  components['schemas']['ProjectConnectionGrant'];
export type ProjectConnectionGrantList =
  components['schemas']['ProjectConnectionGrantList'];
export type ConnectionGrantRequest =
  components['schemas']['ConnectionGrantRequest'];
export type UserPreferences = components['schemas']['UserPreferences'];
export type UserPreferencesUpdateRequest =
  components['schemas']['UserPreferencesUpdateRequest'];
export type HostBackup = components['schemas']['HostBackup'];
export type HostBackupList = components['schemas']['HostBackupList'];
export type FullInstanceBackupEntry =
  components['schemas']['FullInstanceBackupEntry'];
export type FullInstanceBackupStatus =
  components['schemas']['FullInstanceBackupStatus'];
export type FullInstanceBackupOverview =
  components['schemas']['FullInstanceBackupOverview'];
export type DiagnosticsBundle = components['schemas']['DiagnosticsBundle'];
export type TlsStatus = components['schemas']['TlsStatus'];
export type TlsImportRequest = components['schemas']['TlsImportRequest'];
export type OpenApiDocument = {
  info?: {
    title?: string;
    version?: string;
    description?: string;
  };
};
export type Organization = components['schemas']['Organization'];
export type OrganizationInvitation =
  components['schemas']['OrganizationInvitation'];
export type OrganizationMember = components['schemas']['OrganizationMember'];
export type ProjectMember = components['schemas']['ProjectMember'];
export type ProjectMemberRequest = components['schemas']['ProjectMemberRequest'];
export type ServiceIdentity = components['schemas']['ServiceIdentity'];
export type ServiceIdentityToken = ServiceIdentity['tokens'][number];
export type ServiceIdentityCreateRequest =
  components['schemas']['ServiceIdentityCreateRequest'];
export type ServiceIdentityUpdateRequest =
  components['schemas']['ServiceIdentityUpdateRequest'];
export type ServiceIdentityRotateRequest =
  components['schemas']['ServiceIdentityRotateRequest'];
export type ServiceIdentityRolesRequest =
  components['schemas']['ServiceIdentityRolesRequest'];
export type ServiceIdentityCreated =
  components['schemas']['ServiceIdentityCreated'];
export type ServiceIdentityTokenCreated =
  components['schemas']['ServiceIdentityTokenCreated'];
export type Agent = components['schemas']['Agent'];
export type AgentProjectRole = components['schemas']['AgentProjectRole'];
export type AgentToken = components['schemas']['AgentToken'];
export type AgentCreateRequest = components['schemas']['AgentCreateRequest'];
export type AgentUpdateRequest = components['schemas']['AgentUpdateRequest'];
export type AgentRotateRequest = components['schemas']['AgentRotateRequest'];
export type AgentCreated = components['schemas']['AgentCreated'];
export type AgentTokenRotated = components['schemas']['AgentTokenRotated'];
export type AgentRevision = components['schemas']['AgentRevision'];
export type OrganizationInvitationRequest =
  components['schemas']['OrganizationInvitationRequest'];
export type Me = {
  mode: string;
  actor: string;
  scopes: string[];
  kind: string;
  userId: string;
  displayName: string;
  principalType?: string;
  serviceIdentityId?: string | null;
  delegatedByUserId?: string | null;
  activeOrganizationId?: string | null;
  permissions?: string[];
  organizations?: {
    organizationId: string;
    name: string;
    description?: string | null;
    ownerUserId: string;
    status?: string;
    isActive?: boolean;
    roles: string[];
  }[];
};
export type Device = {
  id: string;
  actor: string;
  scopes: string[];
  createdAt: string;
  expiresAt: string;
  revokedAt: string | null;
  organizationId?: string | null;
};
export type PairingGrant = {
  code: string;
  url: string;
  fingerprint: string;
  scopes: string[];
  expiresAt: string;
};
export type ApiToken = {
  tokenId: string;
  name: string;
  prefix: string;
  scopes: string[];
  createdAt: string;
  expiresAt: string | null;
  lastUsedAt: string | null;
  revokedAt: string | null;
  organizationId?: string | null;
};
export type CreatedToken = {
  tokenId: string;
  name: string;
  prefix: string;
  token: string;
  scopes: string[];
  expiresAt: string;
};
export type TokenCreateRequest = {
  name: string;
  scopes: string[];
  expiresInDays?: number;
};
export type ReportCatalogResponse = components['schemas']['ReportCatalogResponse'];
export type ReportCatalog = components['schemas']['ReportCatalog'];
export type ReportDatasetDescriptor =
  components['schemas']['ReportDatasetDescriptor'];
export type ReportFieldDescriptor = components['schemas']['ReportFieldDescriptor'];
export type ReportDefinition = components['schemas']['ReportDefinition'];
export type ReportDefinitionVersion =
  components['schemas']['ReportDefinitionVersion'];
export type ReportTemplate = components['schemas']['ReportTemplate'];
export type ReportTemplateVersion = components['schemas']['ReportTemplateVersion'];
export type ReportBranding = components['schemas']['ReportBranding'];
export type ReportBrandingResponse =
  components['schemas']['ReportBrandingResponse'];
export type ReportProjectTemplateOverride =
  components['schemas']['ReportProjectTemplateOverride'];
export type ReportGeneration = components['schemas']['ReportGenerationDto'];
export type ReportGenerationRequest =
  components['schemas']['ReportGenerationRequestDto'];
export type ReportGenerationRefreshRequest =
  components['schemas']['ReportGenerationRefreshRequestDto'];
export type ReportPreviewRequest = components['schemas']['ReportPreviewRequest'];
export type ReportPreviewResponse =
  components['schemas']['ReportPreviewResponse'];
export type ReportPreviewDataset =
  components['schemas']['ReportPreviewDataset'];
export type ReportPreviewColumn = components['schemas']['ReportPreviewColumn'];
export type ReportSection = components['schemas']['ReportSection'];
export type ReportBinding = components['schemas']['ReportBinding'];
export type ReportParameter = components['schemas']['ReportParameter'];
