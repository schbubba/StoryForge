import { request, requestText } from './http';
import type {
  ArtifactDecision,
  ArtifactDecisionRequest,
  ArtifactDiff,
  ArtifactList,
  ArtifactRating,
  ArtifactRatingList,
  ArtifactRatingRequest,
  ArtifactRevision,
  ArtifactRevisionDecisionRequest,
  ArtifactRevisionList,
  ArtifactRevisionRequest,
  ArtifactVersionDetail,
  QaReport,
  QaStatus,
} from './types';

export const artifactsApi = {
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
};
