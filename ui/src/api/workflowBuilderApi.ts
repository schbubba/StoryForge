import type { components } from './generated/schema';
import { ifMatch, request, requestDetailed } from './http';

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
export type BuilderDraftWithEtag = {
  draft: BuilderDraft;
  etag: string | null;
};

export const workflowBuilderApi = {
  listTemplates: () =>
    request<BuilderTemplate[]>('/api/workflow-builder/templates'),

  listDrafts: () =>
    request<BuilderDraftSummary[]>('/api/workflow-builder/drafts'),

  createDraft: async (
    body: BuilderCreateRequest = {},
  ): Promise<BuilderDraftWithEtag> => {
    const { data, etag } = await requestDetailed<BuilderDraft>(
      '/api/workflow-builder/drafts',
      {
        method: 'POST',
        body: JSON.stringify(body),
      },
    );
    return { draft: data, etag };
  },

  getDraft: async (draftId: string): Promise<BuilderDraftWithEtag> => {
    const { data, etag } = await requestDetailed<BuilderDraft>(
      `/api/workflow-builder/drafts/${encodeURIComponent(draftId)}`,
    );
    return { draft: data, etag };
  },

  updateDraft: async (
    draftId: string,
    content: BuilderDraftContent,
    etag: string | null = null,
  ): Promise<BuilderDraftWithEtag> => {
    const { data, etag: updatedEtag } = await requestDetailed<BuilderDraft>(
      `/api/workflow-builder/drafts/${encodeURIComponent(draftId)}`,
      {
        method: 'PUT',
        body: JSON.stringify(content),
        headers: ifMatch(etag),
      },
    );
    return { draft: data, etag: updatedEtag };
  },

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

  importDraft: async (
    body: BuilderImportRequest,
  ): Promise<BuilderDraftWithEtag> => {
    const { data, etag } = await requestDetailed<BuilderDraft>(
      '/api/workflow-builder/import',
      {
        method: 'POST',
        body: JSON.stringify(body),
      },
    );
    return { draft: data, etag };
  },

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
