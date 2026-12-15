import type { WorkflowDetail } from '../api/client';

export type UploadInputResult = { value: string } | { error: string };

/** Turn uploaded text into a model-driven run input value. */
export function fillInputFromUpload(
  selected: WorkflowDetail,
  inputName: string,
  text: string,
): UploadInputResult {
  const input = selected.inputs.find((item) => item.name === inputName);
  const model = selected.models.find((item) => item.path === input?.model);
  if (model?.kind === 'text') {
    return { value: JSON.stringify(text) };
  }
  if (model?.kind === 'binary') {
    return { error: 'Binary run inputs are not supported by the host run input API yet.' };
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
