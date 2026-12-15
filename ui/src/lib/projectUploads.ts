import type { ArtifactFamily, UploadResult } from '../api/client';
import { baseName } from './format';

export const DEFAULT_MAX_UPLOAD_BYTES = 25 * 1024 * 1024;
export const ALLOWED_UPLOAD_TYPES = ['.md', '.txt', '.png', '.jpg', '.jpeg', '.webp'] as const;
export const ALLOWED_UPLOAD_TYPES_TEXT = '.md, .txt, .png, .jpg, .jpeg or .webp';
export const UPLOAD_ACCEPT = [
  ...ALLOWED_UPLOAD_TYPES,
  'text/markdown',
  'text/plain',
  'image/png',
  'image/jpeg',
  'image/webp',
].join(',');

const TEXT_TYPES = new Set(['.md', '.txt']);

export function uploadExtension(fileName: string): string {
  const name = baseName(fileName);
  const dot = name.lastIndexOf('.');
  return dot > 0 ? name.slice(dot).toLowerCase() : '';
}

export function isAllowedUploadType(fileName: string): boolean {
  return ALLOWED_UPLOAD_TYPES.includes(
    uploadExtension(fileName) as (typeof ALLOWED_UPLOAD_TYPES)[number],
  );
}

export function supportsRunInputs(mediaType: string, fileName?: string | null): boolean {
  if (fileName && TEXT_TYPES.has(uploadExtension(fileName))) {
    return true;
  }
  return mediaType.toLowerCase().startsWith('text/');
}

export function uploadDownloadUrl(projectId: string, artifactId: string): string {
  return `/api/projects/${encodeURIComponent(projectId)}/uploads/` +
    encodeURIComponent(artifactId);
}

export function uploadRunInputsUrl(projectId: string, artifactId: string): string {
  return `/?project=${encodeURIComponent(projectId)}&upload=${encodeURIComponent(artifactId)}`;
}

export function uploadFamilyFromResult(result: UploadResult): ArtifactFamily {
  return {
    artifactId: result.artifactId,
    artifactType: 'upload',
    episodeId: null,
    versions: [
      {
        artifactId: result.artifactId,
        version: 1,
        artifactType: 'upload',
        status: 'draft',
        episodeId: null,
        contentHash: result.artifactId,
        runId: '',
        stepId: '',
        attempt: 0,
        mediaType: result.contentType,
        byteLength: result.sizeBytes,
        createdAt: new Date().toISOString(),
        fileName: result.fileName,
      },
    ],
  };
}
