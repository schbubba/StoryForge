import type { ArtifactFamily, ArtifactVersionSummary } from '../api/client';
import { baseName } from './format';
import { uploadDownloadUrl } from './projectUploads';

export const TEXT_PREVIEW_LIMIT_BYTES = 256 * 1024;
export const DIFF_LIMIT_BYTES = 1024 * 1024;
export const PREVIEW_CHAR_LIMIT = 200_000;

export type ArtifactPreviewKind =
  | 'json'
  | 'text'
  | 'image'
  | 'audio'
  | 'video'
  | 'unsupported';

export function artifactPreviewKind(mediaType: string): ArtifactPreviewKind {
  const normalized = mediaType.split(';')[0].trim().toLowerCase();
  if (normalized === 'application/json' || normalized.endsWith('+json')) {
    return 'json';
  }
  if (normalized.startsWith('text/')) {
    return 'text';
  }
  if (normalized.startsWith('image/')) {
    return 'image';
  }
  if (normalized.startsWith('audio/')) {
    return 'audio';
  }
  if (normalized.startsWith('video/')) {
    return 'video';
  }
  return 'unsupported';
}

export const isTextArtifact = (mediaType: string) => {
  const kind = artifactPreviewKind(mediaType);
  return kind === 'json' || kind === 'text';
};

export function artifactDownloadName(detail: {
  fileName?: string | null;
  artifactId: string;
  version: number;
}) {
  const source = detail.fileName?.trim() || detail.artifactId;
  const clean = baseName(source);
  if (detail.fileName?.trim()) {
    return clean;
  }
  return `${clean}-v${detail.version}`;
}

export function artifactContentUrl(
  projectId: string,
  artifactId: string,
  version: number,
  artifactType?: string,
) {
  if (artifactType === 'upload') {
    return uploadDownloadUrl(projectId, artifactId);
  }
  return (
    `/api/artifacts/${encodeURIComponent(artifactId)}` +
    `/versions/${version}/content?projectId=${encodeURIComponent(projectId)}`
  );
}

export function formatArtifactText(
  text: string,
  kind: ArtifactPreviewKind,
): { text: string; invalidJson: boolean } {
  if (kind !== 'json') {
    return { text, invalidJson: false };
  }
  try {
    return {
      text: JSON.stringify(JSON.parse(text) as unknown, null, 2),
      invalidJson: false,
    };
  } catch {
    return { text, invalidJson: true };
  }
}

export const artifactHasRunSource = (artifactType: string) =>
  artifactType !== 'upload' && artifactType !== 'revision';

export const artifactBrowserUrl = (
  projectId: string,
  artifactId: string,
  version: number,
) =>
  `/artifacts?project=${encodeURIComponent(
    projectId,
  )}&artifact=${encodeURIComponent(artifactId)}&version=${version}`;

export function familyDisplayName(family: ArtifactFamily) {
  const fileName = family.versions.find((version) => version.fileName)?.fileName;
  return baseName(fileName ?? family.artifactId);
}

export function previousFamilyVersion(
  versions: ArtifactVersionSummary[],
  current: number,
) {
  const others = versions
    .filter((version) => version.version !== current)
    .sort((left, right) => right.version - left.version);
  return (
    others.find((version) => version.version < current) ??
    others.find((version) => version.version > current) ??
    null
  );
}

export function filterArtifactFamilies(
  families: ArtifactFamily[],
  query: string,
): ArtifactFamily[] {
  const terms = query
    .trim()
    .toLowerCase()
    .split(/\s+/)
    .filter(Boolean);
  if (terms.length === 0) {
    return families;
  }
  const matches: ArtifactFamily[] = [];
  for (const family of families) {
    const familyText = `${family.artifactId} ${family.artifactType} ${
      family.episodeId ?? ''
    }`;
    const versions = family.versions.filter((version) => {
      const text = [
        familyText,
        version.artifactId,
        `v${version.version}`,
        `version ${version.version}`,
        version.artifactType,
        version.status,
        version.mediaType,
        version.runId,
        version.stepId,
        version.attempt ? `attempt ${version.attempt}` : '',
        version.contentHash ?? '',
        version.fileName ? baseName(version.fileName) : '',
      ]
        .join(' ')
        .toLowerCase();
      return terms.every((term) => text.includes(term));
    });
    if (versions.length > 0) {
      matches.push({ ...family, versions });
    }
  }
  return matches;
}

