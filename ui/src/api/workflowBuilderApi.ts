import type { components } from './generated/schema';
import { request } from './http';

export type BuilderTemplate = components['schemas']['WorkflowBuilderTemplate'];
export type BuilderDraftSummary =
  components['schemas']['WorkflowBuilderDraftSummary'];
export type BuilderDraft = components['schemas']['WorkflowBuilderDraft'];
export type BuilderDraftContent =
  components['schemas']['WorkflowBuilderDraftContent'];
export type BuilderDiagnostic =
  components['schemas']['WorkflowBuilderDiagnostic'];
export type BuilderValidationResponse =
  components['schemas']['WorkflowBuilderValidationResponse'];
export type BuilderExport = components['schemas']['WorkflowBuilderExport'];
export type BuilderImportRequest =
  components['schemas']['WorkflowBuilderImportRequest'];
export type BuilderPublishResponse =
  components['schemas']['WorkflowBuilderPublishResponse'];
export type BuilderTestRunRequest =
  components['schemas']['WorkflowBuilderTestRunRequest'];
export type BuilderCreateRequest =
  components['schemas']['WorkflowBuilderCreateRequest'];

export const workflowBuilderApi = {
  listTemplates: () =>
    request<BuilderTemplate[]>('/api/workflow-builder/templates'),

  listDrafts: () =>
    request<BuilderDraftSummary[]>('/api/workflow-builder/drafts'),

  createDraft: (body: BuilderCreateRequest = {}) =>
    request<BuilderDraft>('/api/workflow-builder/drafts', {
      method: 'POST',
      body: JSON.stringify(body),
    }),

  getDraft: (draftId: string) =>
    request<BuilderDraft>(
      `/api/workflow-builder/drafts/${encodeURIComponent(draftId)}`,
    ),

  updateDraft: (draftId: string, content: BuilderDraftContent) =>
    request<BuilderDraft>(
      `/api/workflow-builder/drafts/${encodeURIComponent(draftId)}`,
      {
        method: 'PUT',
        body: JSON.stringify(content),
      },
    ),

  deleteDraft: (draftId: string) =>
    request<void>(`/api/workflow-builder/drafts/${encodeURIComponent(draftId)}`, {
      method: 'DELETE',
    }),

  validateDraft: (draftId: string) =>
    request<BuilderValidationResponse>(
      `/api/workflow-builder/drafts/${encodeURIComponent(draftId)}/validate`,
      { method: 'POST' },
    ),

  exportDraft: (draftId: string) =>
    request<BuilderExport>(
      `/api/workflow-builder/drafts/${encodeURIComponent(draftId)}/export`,
    ),

  importDraft: (body: BuilderImportRequest) =>
    request<BuilderDraft>('/api/workflow-builder/import', {
      method: 'POST',
      body: JSON.stringify(body),
    }),

  publishDraft: (draftId: string) =>
    request<BuilderPublishResponse>(
      `/api/workflow-builder/drafts/${encodeURIComponent(draftId)}/publish`,
      { method: 'POST' },
    ),

  listVersions: (id: string) =>
    request<components['schemas']['WorkflowPackageSummary'][]>(
      `/api/workflow-builder/versions/${encodeURIComponent(id)}`,
    ),

  testDraft: (draftId: string, body: BuilderTestRunRequest) =>
    request<components['schemas']['WorkflowRunStartResponse']>(
      `/api/workflow-builder/drafts/${encodeURIComponent(draftId)}/test`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  exportPublished: (id: string, version: string) =>
    request<BuilderExport>(
      `/api/workflows/${encodeURIComponent(id)}/${encodeURIComponent(version)}/export`,
    ),
};
