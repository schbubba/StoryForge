import type { WorkflowDetail } from '../api/client';

export type UploadInputKind = 'text' | 'binary' | 'object';

/** How an uploaded project file fills one workflow input. */
export function uploadInputKind(
  selected: WorkflowDetail,
  inputName: string,
): UploadInputKind {
  const input = selected.inputs.find((item) => item.name === inputName);
  const model = selected.models.find((item) => item.path === input?.model);
  if (model?.kind === 'text') {
    return 'text';
  }
  if (model?.kind === 'binary') {
    return 'binary';
  }
  return 'object';
}

/** Build the upload reference the host stages for a binary input. */
export function uploadReferenceValue(uploadId: string): string | null {
  const trimmed = uploadId.trim();
  if (!trimmed) {
    return null;
  }
  return JSON.stringify({ uploadArtifactId: trimmed }, null, 2);
}
