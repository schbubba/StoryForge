import type { WorkflowDetail } from '../api/client';

export type UploadInputResult = { value: string } | { error: string };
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
export function uploadReferenceValue(uploadId: string): UploadInputResult {
  const trimmed = uploadId.trim();
  if (!trimmed) {
    return { error: 'The uploaded file is missing an artifact id.' };
  }
  return {
    value: JSON.stringify({ uploadArtifactId: trimmed }, null, 2),
  };
}

/** Turn an uploaded project file's text into a text or object run input value. */
export function fillInputFromUpload(
  selected: WorkflowDetail,
  inputName: string,
  text: string,
): UploadInputResult {
  const kind = uploadInputKind(selected, inputName);
  if (kind === 'text') {
    return { value: JSON.stringify(text) };
  }
  if (kind === 'binary') {
    return { error: 'Binary inputs use an upload artifact reference.' };
  }

  let parsed: unknown;
  try {
    parsed = JSON.parse(text);
  } catch {
    return {
      error:
        `The uploaded file is not valid JSON for the "${inputName}" input. Add a JSON file ` +
        'or enter the JSON value directly.',
    };
  }
  if (parsed === null || typeof parsed !== 'object' || Array.isArray(parsed)) {
    return {
      error: `The uploaded file must contain a JSON object for the "${inputName}" input.`,
    };
  }
  return { value: JSON.stringify(parsed, null, 2) };
}
