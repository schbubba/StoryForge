import { request } from './http';
import type {
  ReportBranding,
  ReportBrandingResponse,
  ReportCatalogResponse,
  ReportDefinition,
  ReportDefinitionVersion,
  ReportGeneration,
  ReportGenerationRefreshRequest,
  ReportGenerationRequest,
  ReportPreviewRequest,
  ReportPreviewResponse,
  ReportProjectTemplateOverride,
  ReportTemplate,
  ReportTemplateVersion,
} from './types';

let keySequence = 0;

export function newReportingIdempotencyKey(prefix = 'reporting-ui'): string {
  const random =
    typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function'
      ? crypto.randomUUID()
      : `${Date.now().toString(36)}-${(keySequence += 1).toString(36)}`;
  return `${prefix}-${random}`;
}

const enc = encodeURIComponent;
const orgReporting = (organizationId: string) =>
  `/api/organizations/${enc(organizationId)}/reporting`;
const projectReporting = (projectId: string) =>
  `/api/projects/${enc(projectId)}/reporting`;
const jsonBody = (method: string, body: unknown): RequestInit => ({
  method,
  body: JSON.stringify(body),
});
const idempotentPost = (
  body: unknown | undefined,
  prefix: string,
): RequestInit => ({
  method: 'POST',
  headers: { 'Idempotency-Key': newReportingIdempotencyKey(prefix) },
  ...(body === undefined ? {} : { body: JSON.stringify(body) }),
});

export const reportingApi = {
  reportCatalog: (organizationId: string) =>
    request<ReportCatalogResponse>(`${orgReporting(organizationId)}/catalog`),

  projectReportCatalog: (projectId: string) =>
    request<ReportCatalogResponse>(`${projectReporting(projectId)}/catalog`),

  reportDefinitions: (organizationId: string) =>
    request<ReportDefinitionVersion[]>(
      `${orgReporting(organizationId)}/definitions`,
    ),

  reportDefinitionVersion: (
    organizationId: string,
    reportKey: string,
    version: number,
  ) =>
    request<ReportDefinitionVersion>(
      `${orgReporting(organizationId)}/definitions/${enc(reportKey)}` +
        `/versions/${version}`,
    ),

  createReportDefinition: (
    organizationId: string,
    definition: ReportDefinition,
  ) =>
    request<ReportDefinitionVersion>(
      `${orgReporting(organizationId)}/definitions`,
      jsonBody('POST', definition),
    ),

  createReportDefinitionVersion: (
    organizationId: string,
    reportKey: string,
    definition: ReportDefinition,
  ) =>
    request<ReportDefinitionVersion>(
      `${orgReporting(organizationId)}/definitions/${enc(reportKey)}/versions`,
      jsonBody('POST', definition),
    ),

  updateReportDefinitionDraft: (
    organizationId: string,
    reportKey: string,
    version: number,
    definition: ReportDefinition,
  ) =>
    request<ReportDefinitionVersion>(
      `${orgReporting(organizationId)}/definitions/${enc(reportKey)}` +
        `/versions/${version}`,
      jsonBody('PUT', definition),
    ),

  publishReportDefinitionVersion: (
    organizationId: string,
    reportKey: string,
    version: number,
  ) =>
    request<ReportDefinitionVersion>(
      `${orgReporting(organizationId)}/definitions/${enc(reportKey)}` +
        `/versions/${version}/publish`,
      { method: 'POST' },
    ),

  archiveReportDefinitionVersion: (
    organizationId: string,
    reportKey: string,
    version: number,
  ) =>
    request<ReportDefinitionVersion>(
      `${orgReporting(organizationId)}/definitions/${enc(reportKey)}` +
        `/versions/${version}/archive`,
      { method: 'POST' },
    ),

  reportTemplates: (organizationId: string) =>
    request<ReportTemplateVersion[]>(
      `${orgReporting(organizationId)}/templates`,
    ),

  reportTemplateVersion: (
    organizationId: string,
    templateKey: string,
    version: number,
  ) =>
    request<ReportTemplateVersion>(
      `${orgReporting(organizationId)}/templates/${enc(templateKey)}` +
        `/versions/${version}`,
    ),

  createReportTemplate: (
    organizationId: string,
    template: ReportTemplate,
  ) =>
    request<ReportTemplateVersion>(
      `${orgReporting(organizationId)}/templates`,
      jsonBody('POST', template),
    ),

  createReportTemplateVersion: (
    organizationId: string,
    templateKey: string,
    template: ReportTemplate,
  ) =>
    request<ReportTemplateVersion>(
      `${orgReporting(organizationId)}/templates/${enc(templateKey)}/versions`,
      jsonBody('POST', template),
    ),

  updateReportTemplateDraft: (
    organizationId: string,
    templateKey: string,
    version: number,
    template: ReportTemplate,
  ) =>
    request<ReportTemplateVersion>(
      `${orgReporting(organizationId)}/templates/${enc(templateKey)}` +
        `/versions/${version}`,
      jsonBody('PUT', template),
    ),

  publishReportTemplateVersion: (
    organizationId: string,
    templateKey: string,
    version: number,
  ) =>
    request<ReportTemplateVersion>(
      `${orgReporting(organizationId)}/templates/${enc(templateKey)}` +
        `/versions/${version}/publish`,
      { method: 'POST' },
    ),

  archiveReportTemplateVersion: (
    organizationId: string,
    templateKey: string,
    version: number,
  ) =>
    request<ReportTemplateVersion>(
      `${orgReporting(organizationId)}/templates/${enc(templateKey)}` +
        `/versions/${version}/archive`,
      { method: 'POST' },
    ),

  reportBranding: (organizationId: string) =>
    request<ReportBrandingResponse>(`${orgReporting(organizationId)}/branding`),

  saveReportBranding: (organizationId: string, branding: ReportBranding) =>
    request<ReportBrandingResponse>(
      `${orgReporting(organizationId)}/branding`,
      jsonBody('PUT', branding),
    ),

  projectTemplateOverride: (organizationId: string, projectId: string) =>
    request<ReportProjectTemplateOverride>(
      `${orgReporting(organizationId)}/projects/${enc(projectId)}/template`,
    ),

  saveProjectTemplateOverride: (
    organizationId: string,
    projectId: string,
    body: { templateKey: string; templateVersion: number },
  ) =>
    request<ReportProjectTemplateOverride>(
      `${orgReporting(organizationId)}/projects/${enc(projectId)}/template`,
      jsonBody('PUT', body),
    ),

  organizationGenerations: (organizationId: string) =>
    request<ReportGeneration[]>(
      `${orgReporting(organizationId)}/generations?limit=50`,
    ),

  organizationGeneration: (organizationId: string, generationId: string) =>
    request<ReportGeneration>(
      `${orgReporting(organizationId)}/generations/${enc(generationId)}`,
    ),

  requestOrganizationGeneration: (
    organizationId: string,
    body: ReportGenerationRequest,
  ) =>
    request<ReportGeneration>(
      `${orgReporting(organizationId)}/generations`,
      idempotentPost(body, 'report-generation'),
    ),

  refreshOrganizationGeneration: (
    organizationId: string,
    generationId: string,
    body: ReportGenerationRefreshRequest = {},
  ) =>
    request<ReportGeneration>(
      `${orgReporting(organizationId)}/generations/${enc(generationId)}/refresh`,
      idempotentPost(body, 'report-refresh'),
    ),

  regenerateOrganizationGeneration: (
    organizationId: string,
    generationId: string,
  ) =>
    request<ReportGeneration>(
      `${orgReporting(organizationId)}/generations/${enc(generationId)}/regenerate`,
      idempotentPost(undefined, 'report-regenerate'),
    ),

  cancelOrganizationGeneration: (
    organizationId: string,
    generationId: string,
  ) =>
    request<ReportGeneration>(
      `${orgReporting(organizationId)}/generations/${enc(generationId)}/cancel`,
      { method: 'POST' },
    ),

  projectReportDefinitions: (projectId: string) =>
    request<ReportDefinitionVersion[]>(
      `${projectReporting(projectId)}/definitions`,
    ),

  projectGenerations: (projectId: string) =>
    request<ReportGeneration[]>(
      `${projectReporting(projectId)}/generations?limit=50`,
    ),

  projectGeneration: (projectId: string, generationId: string) =>
    request<ReportGeneration>(
      `${projectReporting(projectId)}/generations/${enc(generationId)}`,
    ),

  requestProjectGeneration: (
    projectId: string,
    body: ReportGenerationRequest,
  ) =>
    request<ReportGeneration>(
      `${projectReporting(projectId)}/generations`,
      idempotentPost(body, 'report-generation'),
    ),

  refreshProjectGeneration: (
    projectId: string,
    generationId: string,
    body: ReportGenerationRefreshRequest = {},
  ) =>
    request<ReportGeneration>(
      `${projectReporting(projectId)}/generations/${enc(generationId)}/refresh`,
      idempotentPost(body, 'report-refresh'),
    ),

  regenerateProjectGeneration: (projectId: string, generationId: string) =>
    request<ReportGeneration>(
      `${projectReporting(projectId)}/generations/${enc(generationId)}/regenerate`,
      idempotentPost(undefined, 'report-regenerate'),
    ),

  cancelProjectGeneration: (projectId: string, generationId: string) =>
    request<ReportGeneration>(
      `${projectReporting(projectId)}/generations/${enc(generationId)}/cancel`,
      { method: 'POST' },
    ),

  previewOrganizationReport: (
    organizationId: string,
    body: ReportPreviewRequest,
  ) =>
    request<ReportPreviewResponse>(
      `${orgReporting(organizationId)}/preview`,
      jsonBody('POST', body),
    ),

  previewProjectReport: (projectId: string, body: ReportPreviewRequest) =>
    request<ReportPreviewResponse>(
      `${projectReporting(projectId)}/preview`,
      jsonBody('POST', body),
    ),
};
