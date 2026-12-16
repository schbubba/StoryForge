import type { ExportFile } from '../api/client';
import type { ExportLineageSource } from './deliverables';
import { baseName } from './format';

export interface StoredExport {
  export: {
    exportId: string;
    projectId: string;
    fileName: string;
    mediaType: string;
    sizeBytes: number;
    createdAt: string;
  };
  sources: ExportLineageSource[];
}

export const EXPORT_FORMAT_LABEL = 'Markdown document (.md)';

const STORAGE_PREFIX = 'storivara.lastExport.v1.';
const EXPORT_ID_PATTERN = /^export-[A-Za-z0-9-]+$/;

function storageKey(projectId: string) {
  return `${STORAGE_PREFIX}${projectId}`;
}

export function safeExportFileName(value: string) {
  const name = baseName(value.trim());
  return name === 'file' ? 'project.md' : name;
}

export function exportDownloadUrl(exportId: string) {
  return `/api/exports/${encodeURIComponent(exportId)}`;
}

export function buildStoredExport(
  projectId: string,
  file: ExportFile,
  sources: ExportLineageSource[],
): StoredExport {
  return {
    export: {
      exportId: file.exportId,
      projectId,
      fileName: safeExportFileName(file.fileName),
      mediaType: file.mediaType || 'text/markdown; charset=utf-8',
      sizeBytes: Number.isFinite(file.sizeBytes) ? file.sizeBytes : 0,
      createdAt: file.createdAt,
    },
    sources,
  };
}

function parseSource(value: unknown): ExportLineageSource | null {
  if (!value || typeof value !== 'object') {
    return null;
  }
  const item = value as Record<string, unknown>;
  if (
    typeof item.artifactId !== 'string' ||
    !item.artifactId.trim() ||
    typeof item.version !== 'number' ||
    !Number.isInteger(item.version) ||
    item.version < 1 ||
    (item.runId !== null && typeof item.runId !== 'string')
  ) {
    return null;
  }
  return {
    artifactId: item.artifactId,
    version: item.version,
    runId: item.runId === null ? null : item.runId,
  };
}

export function parseStoredExport(
  projectId: string,
  raw: string | null,
): StoredExport | null {
  if (!raw) {
    return null;
  }
  let parsed: unknown;
  try {
    parsed = JSON.parse(raw);
  } catch {
    return null;
  }
  if (!parsed || typeof parsed !== 'object') {
    return null;
  }
  const value = parsed as Record<string, unknown>;
  const item = value.export;
  if (!item || typeof item !== 'object' || !Array.isArray(value.sources)) {
    return null;
  }
  const data = item as Record<string, unknown>;
  if (
    typeof data.exportId !== 'string' ||
    data.exportId.length > 120 ||
    !EXPORT_ID_PATTERN.test(data.exportId) ||
    data.projectId !== projectId ||
    typeof data.fileName !== 'string' ||
    !data.fileName.trim() ||
    typeof data.mediaType !== 'string' ||
    typeof data.sizeBytes !== 'number' ||
    !Number.isFinite(data.sizeBytes) ||
    data.sizeBytes < 0 ||
    typeof data.createdAt !== 'string'
  ) {
    return null;
  }
  const sources: ExportLineageSource[] = [];
  for (const entry of value.sources) {
    const source = parseSource(entry);
    if (!source) {
      return null;
    }
    sources.push(source);
  }
  return {
    export: {
      exportId: data.exportId,
      projectId,
      fileName: safeExportFileName(data.fileName),
      mediaType: data.mediaType,
      sizeBytes: data.sizeBytes,
      createdAt: data.createdAt,
    },
    sources,
  };
}

export function loadStoredExport(projectId: string): StoredExport | null {
  try {
    return parseStoredExport(
      projectId,
      window.sessionStorage.getItem(storageKey(projectId)),
    );
  } catch {
    return null;
  }
}

export function saveStoredExport(projectId: string, value: StoredExport) {
  try {
    window.sessionStorage.setItem(
      storageKey(projectId),
      JSON.stringify({
        export: {
          exportId: value.export.exportId,
          projectId,
          fileName: safeExportFileName(value.export.fileName),
          mediaType: value.export.mediaType,
          sizeBytes: value.export.sizeBytes,
          createdAt: value.export.createdAt,
        },
        sources: value.sources,
      }),
    );
  } catch {
    // Storage can be unavailable in a private window; the export still works in memory.
  }
}
