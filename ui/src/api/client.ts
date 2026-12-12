import type { components } from './generated/schema';

export type WorkflowSummary = components['schemas']['WorkflowPackageSummary'];
export type WorkflowDetail = components['schemas']['WorkflowPackageDetail'];
export type WorkflowRunSummary = components['schemas']['WorkflowRunSummary'];
export type WorkflowRunDetail = components['schemas']['WorkflowRunDetail'];
export type WorkflowRunEvent = components['schemas']['WorkflowRunEvent'];
export type Diagnostic = components['schemas']['WorkflowDiagnostic'];
export type StartRunRequest = components['schemas']['WorkflowRunStartRequest'];
export type DecisionRequest = components['schemas']['WorkflowDecisionRequest'];

export class ApiError extends Error {
  readonly status: number;
  readonly diagnostics: Diagnostic[];

  constructor(message: string, status: number, diagnostics: Diagnostic[] = []) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.diagnostics = diagnostics;
  }
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await fetch(path, {
    ...init,
    headers: {
      Accept: 'application/json',
      ...(init?.body ? { 'Content-Type': 'application/json' } : {}),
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
    const problem = body as { error?: string; diagnostics?: Diagnostic[] } | null;
    throw new ApiError(
      problem?.error ?? `Request failed with status ${response.status}.`,
      response.status,
      problem?.diagnostics ?? [],
    );
  }

  return body as T;
}

export const api = {
  listWorkflows: () => request<components['schemas']['WorkflowListResponse']>('/api/workflows'),

  getWorkflow: (id: string, version: string) =>
    request<WorkflowDetail>(
      `/api/workflows/${encodeURIComponent(id)}/${encodeURIComponent(version)}`,
    ),

  listRuns: (limit = 50) => request<WorkflowRunSummary[]>(`/api/runs?limit=${limit}`),

  startRun: (start: StartRunRequest) =>
    request<components['schemas']['WorkflowRunStartResponse']>('/api/runs', {
      method: 'POST',
      body: JSON.stringify(start),
    }),

  getRun: (runId: string) =>
    request<WorkflowRunDetail>(`/api/runs/${encodeURIComponent(runId)}`),

  cancelRun: (runId: string) =>
    request<WorkflowRunDetail>(`/api/runs/${encodeURIComponent(runId)}/cancel`, {
      method: 'POST',
    }),

  decide: (runId: string, stepId: string, decision: DecisionRequest) =>
    request<WorkflowRunDetail>(
      `/api/runs/${encodeURIComponent(runId)}/steps/${encodeURIComponent(stepId)}/decision`,
      { method: 'POST', body: JSON.stringify(decision) },
    ),
};

export const isActive = (status: string) =>
  status === 'queued' || status === 'running' || status === 'waiting_for_approval';
