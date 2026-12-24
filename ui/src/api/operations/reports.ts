import { request, requestDetailed } from '../http';

import { newIdempotencyKey, post, queryString } from './shared';

import type { OperationsCounts, OperationsHome, RelatedOperation } from './views';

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

export const reportsApi = {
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
