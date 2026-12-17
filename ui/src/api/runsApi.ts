import type { components } from './generated/schema';
import { request } from './http';
import type {
  DecisionRequest,
  StartRunRequest,
  WorkflowRunArtifact,
  WorkflowRunDetail,
  WorkflowRunSteps,
  WorkflowRunSummary,
} from './types';

export const runsApi = {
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

  decide: (runId: string, stepId: string, decision: DecisionRequest) =>
    request<WorkflowRunDetail>(
      `/api/runs/${encodeURIComponent(runId)}/steps/${encodeURIComponent(stepId)}/decision`,
      { method: 'POST', body: JSON.stringify(decision) },
    ),
};
