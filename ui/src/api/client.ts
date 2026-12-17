import type { components } from './generated/schema';
import { notifySessionExpired, setSessionScopes } from './session';

export type WorkflowSummary = components['schemas']['WorkflowPackageSummary'];
export type WorkflowDetail = components['schemas']['WorkflowPackageDetail'];
export type WorkflowRunSummary = components['schemas']['WorkflowRunSummary'];
export type WorkflowRunDetail = components['schemas']['WorkflowRunDetail'];
export type WorkflowRunEvent = components['schemas']['WorkflowRunEvent'];
export type WorkflowRunStep = components['schemas']['WorkflowRunStep'];
export type WorkflowRunAttempt = components['schemas']['WorkflowRunAttempt'];
export type WorkflowRunSteps = components['schemas']['WorkflowRunSteps'];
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

function shouldNotifySessionExpired(path: string, message: string) {
  const route = path.split('?')[0].toLowerCase();
  if (
    route === '/api/auth/me' ||
    route === '/api/auth/login' ||
    route === '/api/auth/setup'
  ) {
    return false;
  }
  if (route === '/api/auth/password' && message === 'The current password is wrong.') {
    return false;
  }
  return true;
}

export class ApiError extends Error {
  readonly status: number;
  readonly diagnostics: Diagnostic[];
  readonly blockingRunIds: string[];
  readonly blockers: QaBlocker[];
  readonly requestId: string | null;

  constructor(
    message: string,
    status: number,
    diagnostics: Diagnostic[] = [],
    blockingRunIds: string[] = [],
    requestId: string | null = null,
    blockers: QaBlocker[] = [],
  ) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.diagnostics = diagnostics;
    this.blockingRunIds = blockingRunIds;
    this.blockers = blockers;
    this.requestId = requestId;
  }
}

function requestIdFrom(response: Response): string | null {
  const headers = response.headers;
  if (!headers || typeof headers.get !== 'function') {
    return null;
  }
  return headers.get('X-Request-Id');
}

function csrfToken(): string | null {
  const match = document.cookie
    .split('; ')
    .find((item) => item.startsWith('sf_csrf='));
  return match ? decodeURIComponent(match.slice('sf_csrf='.length)) : null;
}

async function requestText(path: string): Promise<string> {
  const response = await fetch(path, {
    headers: { Accept: 'application/json, text/plain' },
  });
  const text = await response.text();
  if (!response.ok) {
    type ProblemBody = {
      error?: string;
      diagnostics?: Diagnostic[];
      blockingRunIds?: string[];
      blockers?: QaBlocker[];
    };
    let problem: ProblemBody | null = null;
    if (text) {
      try {
        problem = JSON.parse(text) as ProblemBody;
      } catch {
        // Keep the status fallback when the body is not JSON.
      }
    }
    const message = problem?.error ?? `Request failed with status ${response.status}.`;
    if (response.status === 401 && shouldNotifySessionExpired(path, message)) {
      notifySessionExpired();
    }
    throw new ApiError(
      message,
      response.status,
      problem?.diagnostics ?? [],
      problem?.blockingRunIds ?? [],
      requestIdFrom(response),
      problem?.blockers ?? [],
    );
  }
  return text;
}

function etagFrom(response: Response): string | null {
  const headers = response.headers;
  if (!headers || typeof headers.get !== 'function') {
    return null;
  }
  return headers.get('ETag');
}

async function requestDetailed<T>(
  path: string,
  init?: RequestInit,
): Promise<{ data: T; etag: string | null }> {
  const method = (init?.method ?? 'GET').toUpperCase();
  const csrf = method === 'GET' || method === 'HEAD' ? null : csrfToken();
  const formData =
    typeof FormData !== 'undefined' && init?.body instanceof FormData;
  const response = await fetch(path, {
    ...init,
    headers: {
      Accept: 'application/json',
      ...(init?.body && !formData ? { 'Content-Type': 'application/json' } : {}),
      ...(csrf ? { 'X-CSRF-Token': csrf } : {}),
      ...(init?.headers ?? {}),
    },
  });

  const text = await response.text();
  let body: unknown = null;
  if (text) {
    try {
      body = JSON.parse(text);
    } catch {
      body = text;
    }
  }

  if (!response.ok) {
    const problem = body as {
      error?: string;
      diagnostics?: Diagnostic[];
      blockingRunIds?: string[];
      blockers?: QaBlocker[];
    } | null;
    const message = problem?.error ?? `Request failed with status ${response.status}.`;
    if (response.status === 401 && shouldNotifySessionExpired(path, message)) {
      notifySessionExpired();
    }
    throw new ApiError(
      message,
      response.status,
      problem?.diagnostics ?? [],
      problem?.blockingRunIds ?? [],
      requestIdFrom(response),
      problem?.blockers ?? [],
    );
  }

  return { data: body as T, etag: etagFrom(response) };
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  return (await requestDetailed<T>(path, init)).data;
}

async function projectWithEtag(
  path: string,
  init?: RequestInit,
): Promise<ProjectWithEtag> {
  const { data, etag } = await requestDetailed<ProjectDetail>(path, init);
  return { project: data, etag };
}

function ifMatch(etag: string | null): RequestInit['headers'] {
  return etag ? { 'If-Match': etag } : undefined;
}

export type Me = {
  mode: string;
  actor: string;
  scopes: string[];
  kind: string;
  userId: string;
  displayName: string;
};

export type Device = {
  id: string;
  actor: string;
  scopes: string[];
  createdAt: string;
  expiresAt: string;
  revokedAt: string | null;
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

export const api = {
  me: async () => {
    const identity = await request<Me>('/api/auth/me');
    setSessionScopes(identity.scopes);
    return identity;
  },

  setup: (token: string, name: string, password: string) =>
    request<unknown>('/api/auth/setup', {
      method: 'POST',
      body: JSON.stringify({ token, name, password }),
    }),

  info: () => request<HostInfo>('/api/info'),

  hostSettings: () => request<HostSettings>('/api/settings'),

  updateHostSettings: (settings: HostSettingsUpdateRequest) =>
    request<HostSettings>('/api/settings', {
      method: 'PATCH',
      body: JSON.stringify(settings),
    }),

  listProviders: () =>
    request<ProviderSettingsList>('/api/settings/providers'),

  verifyProvider: (providerId: string, baseUrl?: string) => {
    const endpoint = baseUrl?.trim();
    return request<ProviderVerification>(
      `/api/settings/providers/${encodeURIComponent(providerId)}/verify`,
      {
        method: 'POST',
        ...(endpoint ? { body: JSON.stringify({ baseUrl: endpoint }) } : {}),
      },
    );
  },

  updateProvider: (providerId: string, update: ProviderUpdateRequest) =>
    request<ProviderSettings>(
      `/api/settings/providers/${encodeURIComponent(providerId)}`,
      { method: 'PATCH', body: JSON.stringify(update) },
    ),

  updateProviderCredential: (providerId: string, apiKey: string | null) =>
    request<ProviderCredentialStatus>(
      `/api/settings/providers/${encodeURIComponent(providerId)}/credential`,
      { method: 'PUT', body: JSON.stringify({ apiKey }) },
    ),

  listConnections: () => request<ConnectionList>('/api/connections'),

  createConnection: (connection: ConnectionCreateRequest) =>
    request<Connection>('/api/connections', {
      method: 'POST',
      body: JSON.stringify(connection),
    }),

  updateConnection: (
    connectionId: string,
    update: ConnectionUpdateRequest,
  ) =>
    request<Connection>(
      `/api/connections/${encodeURIComponent(connectionId)}`,
      { method: 'PATCH', body: JSON.stringify(update) },
    ),

  updateConnectionCredential: (
    connectionId: string,
    apiKey: string | null,
  ) =>
    request<ConnectionCredentialStatus>(
      `/api/connections/${encodeURIComponent(connectionId)}/credential`,
      { method: 'PUT', body: JSON.stringify({ apiKey }) },
    ),

  verifyConnection: (connectionId: string) =>
    request<Connection>(
      `/api/connections/${encodeURIComponent(connectionId)}/verify`,
      { method: 'POST' },
    ),

  listProjectConnections: (projectId: string) =>
    request<ProjectConnectionGrantList>(
      `/api/projects/${encodeURIComponent(projectId)}/connections`,
    ),

  grantProjectConnection: (
    projectId: string,
    connectionId: string,
    grant: ConnectionGrantRequest,
  ) =>
    request<ProjectConnectionGrant>(
      `/api/projects/${encodeURIComponent(projectId)}/connections/` +
        encodeURIComponent(connectionId),
      { method: 'PUT', body: JSON.stringify(grant) },
    ),

  revokeProjectConnectionGrant: (projectId: string, connectionId: string) =>
    request<void>(
      `/api/projects/${encodeURIComponent(projectId)}/connections/` +
        encodeURIComponent(connectionId),
      { method: 'DELETE' },
    ),

  getUserPreferences: () =>
    request<UserPreferences>('/api/user/preferences'),

  updateUserPreferences: (preferences: UserPreferencesUpdateRequest) =>
    request<UserPreferences>('/api/user/preferences', {
      method: 'PATCH',
      body: JSON.stringify(preferences),
    }),

  listProviderModels: (providerId: string) =>
    request<ProviderModelList>(
      `/api/settings/providers/${encodeURIComponent(providerId)}/models`,
    ),

  loadProviderModel: (providerId: string, modelId: string) =>
    request<ProviderModel>(
      `/api/settings/providers/${encodeURIComponent(
        providerId,
      )}/models/${encodeURIComponent(modelId)}/load`,
      { method: 'POST' },
    ),

  unloadProviderModel: (providerId: string, modelId: string) =>
    request<ProviderModel>(
      `/api/settings/providers/${encodeURIComponent(
        providerId,
      )}/models/${encodeURIComponent(modelId)}/unload`,
      { method: 'POST' },
    ),

  listHostBackups: () =>
    request<HostBackupList>('/api/settings/backups'),

  createHostBackup: () =>
    request<HostBackup>('/api/settings/backups', { method: 'POST' }),

  createDiagnosticsBundle: () =>
    request<DiagnosticsBundle>('/api/settings/diagnostics', {
      method: 'POST',
    }),

  downloadDiagnosticsBundle: (bundleId: string) =>
    requestText(
      `/api/settings/diagnostics/${encodeURIComponent(bundleId)}`,
    ),

  tlsStatus: () => request<TlsStatus>('/api/settings/tls'),

  downloadLocalCa: () => requestText('/api/settings/tls/ca'),

  generateHostCertificate: () =>
    request<TlsStatus>('/api/settings/tls/generate', { method: 'POST' }),

  importHostCertificate: (certificate: TlsImportRequest) =>
    request<TlsStatus>('/api/settings/tls/import', {
      method: 'POST',
      body: JSON.stringify(certificate),
    }),

  openApiDocument: () => request<OpenApiDocument>('/openapi.app.json'),

  readiness: () => request<Readiness>('/api/health/ready'),

  readinessSummary: () => request<ReadinessSummary>('/api/health/ready/summary'),

  createExport: (projectId: string) =>
    request<ExportFile>(`/api/projects/${encodeURIComponent(projectId)}/exports`, {
      method: 'POST',
    }),

  login: (name: string, password: string) =>
    request<Me>('/api/auth/login', {
      method: 'POST',
      body: JSON.stringify({ name, password }),
    }),

  logout: async () => {
    await request<void>('/api/auth/logout', { method: 'POST' });
    setSessionScopes(null);
  },

  changePassword: (currentPassword: string, newPassword: string) =>
    request<void>('/api/auth/password', {
      method: 'POST',
      body: JSON.stringify({ currentPassword, newPassword }),
    }),

  devices: () => request<Device[]>('/api/auth/devices'),

  revokeDevice: (id: string) =>
    request<void>(`/api/auth/devices/${encodeURIComponent(id)}`, { method: 'DELETE' }),

  tokens: () => request<ApiToken[]>('/api/auth/tokens'),

  createToken: (token: TokenCreateRequest) =>
    request<CreatedToken>('/api/auth/tokens', {
      method: 'POST',
      body: JSON.stringify(token),
    }),

  revokeToken: (id: string) =>
    request<void>(`/api/auth/tokens/${encodeURIComponent(id)}`, {
      method: 'DELETE',
    }),

  pairingCode: (scopes: string[]) =>
    request<PairingGrant>('/api/auth/pairing-codes', {
      method: 'POST',
      body: JSON.stringify({ scopes, deviceName: 'tablet' }),
    }),

  listWorkflows: () => request<components['schemas']['WorkflowListResponse']>('/api/workflows'),

  getWorkflow: (id: string, version: string) =>
    request<WorkflowDetail>(
      `/api/workflows/${encodeURIComponent(id)}/${encodeURIComponent(version)}`,
    ),

  listRuns: (
    query: {
      limit?: number;
      offset?: number;
      workflowId?: string;
      workflowVersion?: string;
      projectId?: string;
      status?: string;
    } = {},
  ) => {
    const params = new URLSearchParams({
      limit: String(query.limit ?? 50),
      offset: String(query.offset ?? 0),
    });
    if (query.workflowId) {
      params.set('workflowId', query.workflowId);
    }
    if (query.workflowVersion) {
      params.set('workflowVersion', query.workflowVersion);
    }
    if (query.projectId) {
      params.set('projectId', query.projectId);
    }
    if (query.status) {
      params.set('status', query.status);
    }
    return request<WorkflowRunSummary[]>(`/api/runs?${params.toString()}`);
  },

  listProjectRuns: (projectId: string, limit = 200, offset = 0) =>
    request<WorkflowRunSummary[]>(
      `/api/projects/${encodeURIComponent(projectId)}/runs` +
        `?limit=${limit}&offset=${offset}`,
    ),

  listProjectArtifacts: (projectId: string, limit = 200, offset = 0) =>
    request<ArtifactList>(
      `/api/projects/${encodeURIComponent(projectId)}/artifacts` +
        `?limit=${limit}&offset=${offset}`,
    ),

  getArtifactVersion: (projectId: string, artifactId: string, version: number) =>
    request<ArtifactVersionDetail>(
      `/api/artifacts/${encodeURIComponent(artifactId)}/versions/${version}` +
        `?projectId=${encodeURIComponent(projectId)}`,
    ),

  artifactContent: (link: string) => requestText(link),

  getArtifactDiff: (projectId: string, artifactId: string, version: number) =>
    request<ArtifactDiff>(
      `/api/artifacts/${encodeURIComponent(artifactId)}/versions/${version}/diff` +
        `?projectId=${encodeURIComponent(projectId)}`,
    ),

  getArtifactRatings: (projectId: string, artifactId: string, version: number) =>
    request<ArtifactRatingList>(
      `/api/artifacts/${encodeURIComponent(artifactId)}/versions/${version}/ratings` +
        `?projectId=${encodeURIComponent(projectId)}`,
    ),

  recordArtifactDecision: (
    projectId: string,
    artifactId: string,
    version: number,
    decision: ArtifactDecisionRequest,
  ) =>
    request<ArtifactDecision>(
      `/api/artifacts/${encodeURIComponent(artifactId)}/versions/${version}/decision` +
        `?projectId=${encodeURIComponent(projectId)}`,
      { method: 'POST', body: JSON.stringify(decision) },
    ),

  rateArtifact: (
    projectId: string,
    artifactId: string,
    version: number,
    rating: ArtifactRatingRequest,
  ) =>
    request<ArtifactRating>(
      `/api/artifacts/${encodeURIComponent(artifactId)}/versions/${version}/ratings` +
        `?projectId=${encodeURIComponent(projectId)}`,
      { method: 'POST', body: JSON.stringify(rating) },
    ),

  listProjectRevisions: (projectId: string) =>
    request<ArtifactRevisionList>(
      `/api/projects/${encodeURIComponent(projectId)}/revisions`,
    ),

  requestArtifactRevision: (
    projectId: string,
    artifactId: string,
    version: number,
    revision: ArtifactRevisionRequest,
  ) =>
    request<ArtifactRevision>(
      `/api/artifacts/${encodeURIComponent(artifactId)}/versions/${version}/revisions` +
        `?projectId=${encodeURIComponent(projectId)}`,
      { method: 'POST', body: JSON.stringify(revision) },
    ),

  decideArtifactRevision: (
    revisionId: string,
    action: 'accept' | 'reject' | 'rollback',
    decision: ArtifactRevisionDecisionRequest,
  ) =>
    request<ArtifactRevision>(
      `/api/revisions/${encodeURIComponent(revisionId)}/${action}`,
      { method: 'POST', body: JSON.stringify(decision) },
    ),

  getProjectQaStatus: (projectId: string) =>
    request<QaStatus>(
      `/api/projects/${encodeURIComponent(projectId)}/qa/status`,
    ),

  runProjectQaReport: (projectId: string) =>
    request<QaReport>(
      `/api/projects/${encodeURIComponent(projectId)}/qa/reports`,
      { method: 'POST' },
    ),

  listProjects: (includeArchived = false, limit = 50, offset = 0) =>
    request<ProjectSummary[]>(
      `/api/projects?includeArchived=${includeArchived}&limit=${limit}` +
        (offset > 0 ? `&offset=${offset}` : ''),
    ),

  getProject: (projectId: string): Promise<ProjectWithEtag> =>
    projectWithEtag(`/api/projects/${encodeURIComponent(projectId)}`),

  listProjectApprovals: (projectId: string) =>
    request<ProjectApproval[]>(
      `/api/projects/${encodeURIComponent(projectId)}/approvals`,
    ),

  createProject: (project: ProjectCreateRequest) =>
    request<ProjectDetail>('/api/projects', {
      method: 'POST',
      body: JSON.stringify(project),
    }),

  updateProject: (
    projectId: string,
    project: ProjectUpdateRequest,
    etag: string | null = null,
  ): Promise<ProjectWithEtag> =>
    projectWithEtag(`/api/projects/${encodeURIComponent(projectId)}`, {
      method: 'PATCH',
      body: JSON.stringify(project),
      headers: ifMatch(etag),
    }),

  archiveProject: (projectId: string, etag: string | null = null) =>
    projectWithEtag(`/api/projects/${encodeURIComponent(projectId)}/archive`, {
      method: 'POST',
      headers: ifMatch(etag),
    }),

  restoreProject: (projectId: string, etag: string | null = null) =>
    projectWithEtag(`/api/projects/${encodeURIComponent(projectId)}/restore`, {
      method: 'POST',
      headers: ifMatch(etag),
    }),

  uploadProjectFile: (projectId: string, file: File | Blob) => {
    const form = new FormData();
    form.append('file', file);
    return request<UploadResult>(
      `/api/projects/${encodeURIComponent(projectId)}/uploads`,
      { method: 'POST', body: form },
    );
  },

  startRun: (start: StartRunRequest, idempotencyKey?: string) =>
    request<components['schemas']['WorkflowRunStartResponse']>('/api/runs', {
      method: 'POST',
      body: JSON.stringify(start),
      headers: idempotencyKey
        ? { 'Idempotency-Key': idempotencyKey }
        : undefined,
    }),

  getRun: (runId: string) =>
    request<WorkflowRunDetail>(`/api/runs/${encodeURIComponent(runId)}`),

  getRunSteps: (runId: string) =>
    request<WorkflowRunSteps>(
      `/api/runs/${encodeURIComponent(runId)}/steps`,
    ),

  getRunArtifacts: (runId: string) =>
    request<WorkflowRunArtifact[]>(
      `/api/runs/${encodeURIComponent(runId)}/artifacts`,
    ),

  retryRun: (runId: string) =>
    request<WorkflowRunDetail>(`/api/runs/${encodeURIComponent(runId)}/retry`, {
      method: 'POST',
    }),

  retryStep: (runId: string, stepId: string) =>
    request<WorkflowRunDetail>(
      `/api/runs/${encodeURIComponent(runId)}/steps/${encodeURIComponent(stepId)}/retry`,
      { method: 'POST' },
    ),

  resumeRun: (runId: string) =>
    request<WorkflowRunDetail>(`/api/runs/${encodeURIComponent(runId)}/resume`, {
      method: 'POST',
    }),

  cancelRun: (runId: string) =>
    request<WorkflowRunDetail>(`/api/runs/${encodeURIComponent(runId)}/cancel`, {
      method: 'POST',
    }),

  listBatches: (
    query: {
      limit?: number;
      offset?: number;
      projectId?: string;
      status?: string;
    } = {},
  ) => {
    const params = new URLSearchParams({
      limit: String(query.limit ?? 50),
      offset: String(query.offset ?? 0),
    });
    if (query.projectId) {
      params.set('projectId', query.projectId);
    }
    if (query.status) {
      params.set('status', query.status);
    }
    return request<BatchSummary[]>(`/api/batches?${params.toString()}`);
  },

  createBatch: (batch: BatchCreateRequest) =>
    request<BatchDetail>('/api/batches', {
      method: 'POST',
      body: JSON.stringify(batch),
    }),

  getBatch: (batchId: string) =>
    request<BatchDetail>(`/api/batches/${encodeURIComponent(batchId)}`),

  cancelBatch: (batchId: string) =>
    request<BatchDetail>(
      `/api/batches/${encodeURIComponent(batchId)}/cancel`,
      { method: 'POST' },
    ),

  decide: (runId: string, stepId: string, decision: DecisionRequest) =>
    request<WorkflowRunDetail>(
      `/api/runs/${encodeURIComponent(runId)}/steps/${encodeURIComponent(stepId)}/decision`,
      { method: 'POST', body: JSON.stringify(decision) },
    ),
};

export const isActive = (status: string) =>
  status === 'queued' || status === 'running' || status === 'waiting_for_approval';
