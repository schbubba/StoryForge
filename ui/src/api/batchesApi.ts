import { request } from './http';
import type { BatchCreateRequest, BatchDetail, BatchSummary } from './types';

export const batchesApi = {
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
};
