import type { components } from './generated/schema';
import { request } from './http';
import type { WorkflowDetail } from './types';

export const workflowsApi = {
  listWorkflows: () =>
    request<components['schemas']['WorkflowListResponse']>('/api/workflows'),

  getWorkflow: (id: string, version: string) =>
    request<WorkflowDetail>(
      `/api/workflows/${encodeURIComponent(id)}/${encodeURIComponent(version)}`,
    ),

  getWorkflowContracts: () =>
    request<components['schemas']['WorkflowContractsResponse']>(
      '/api/workflow-contracts',
    ),
};
