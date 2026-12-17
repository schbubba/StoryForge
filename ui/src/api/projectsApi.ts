import { ifMatch, projectWithEtag, request } from './http';
import type {
  ExportFile,
  ProjectApproval,
  ProjectCreateRequest,
  ProjectDetail,
  ProjectSummary,
  ProjectUpdateRequest,
  ProjectWithEtag,
  UploadResult,
} from './types';

export const projectsApi = {
  createExport: (projectId: string) =>
    request<ExportFile>(`/api/projects/${encodeURIComponent(projectId)}/exports`, {
      method: 'POST',
    }),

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
};
