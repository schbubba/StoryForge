import type { WorkflowDetail } from '../api/client';
import {
  createInputDraft,
  draftFromObject,
  findInputModel,
  formDraftToJsonText,
  inputDraftToValue,
  isFormModel,
  type InputDraft,
  type WorkflowInput,
} from './workflowInputs';

export const MAX_BATCH_ITEMS = 100;

export interface BatchItemDraft {
  key: number;
  drafts: Record<string, InputDraft>;
  errors: Record<string, string>;
}

export interface BatchItemValidation {
  inputs: Record<string, unknown>;
  errors: Record<string, string>;
}

export interface DraftSwitchResult {
  draft?: InputDraft;
  error?: string;
}

export function createItemDraft(workflow: WorkflowDetail, key: number): BatchItemDraft {
  return {
    key,
    drafts: Object.fromEntries(
      workflow.inputs.map((input) => [
        input.name,
        createInputDraft(findInputModel(workflow, input.name)),
      ]),
    ),
    errors: {},
  };
}

export function errorsForInput(
  errors: Record<string, string>,
  inputName: string,
): Record<string, string> {
  const result: Record<string, string> = {};
  for (const [key, value] of Object.entries(errors)) {
    if (key === inputName) {
      result[''] = value;
    } else if (key.startsWith(`${inputName}.`)) {
      result[key.slice(inputName.length + 1)] = value;
    }
  }
  return result;
}

export function errorsWithoutInput(
  errors: Record<string, string>,
  inputName: string,
): Record<string, string> {
  const next: Record<string, string> = {};
  for (const [key, value] of Object.entries(errors)) {
    if (key !== inputName && !key.startsWith(`${inputName}.`)) {
      next[key] = value;
    }
  }
  return next;
}

/** Validate one item's drafts and map the present values for the batch payload. */
export function validateBatchItem(
  workflow: WorkflowDetail,
  item: BatchItemDraft,
): BatchItemValidation {
  const inputs: Record<string, unknown> = {};
  const errors: Record<string, string> = {};
  for (const input of workflow.inputs) {
    const inputModel = findInputModel(workflow, input.name);
    const draft = item.drafts[input.name] ?? createInputDraft(inputModel);
    const result = inputDraftToValue(workflow, input, draft);
    if (result.error) {
      errors[input.name] = result.error;
    }
    if (result.errors) {
      for (const [path, message] of Object.entries(result.errors)) {
        if (path === '') {
          if (!errors[input.name]) {
            errors[input.name] = message;
          }
        } else {
          const top = path.split(/[.[]/)[0];
          const key = `${input.name}.${top}`;
          if (!errors[key]) {
            errors[key] = message;
          }
        }
      }
    }
    if (result.present) {
      inputs[input.name] = result.value;
    }
  }
  return { inputs, errors };
}

export function toJsonDraft(
  workflow: WorkflowDetail,
  input: WorkflowInput,
  draft: InputDraft | undefined,
): InputDraft | null {
  const selectedModel = findInputModel(workflow, input.name);
  if (!draft || draft.mode !== 'form' || !selectedModel) {
    return null;
  }
  return {
    mode: 'json',
    text: formDraftToJsonText(selectedModel, draft),
  };
}

export function toFormDraft(
  workflow: WorkflowDetail,
  input: WorkflowInput,
  draft: InputDraft | undefined,
): DraftSwitchResult {
  const selectedModel = findInputModel(workflow, input.name);
  if (
    !draft ||
    draft.mode !== 'json' ||
    !selectedModel ||
    !isFormModel(selectedModel)
  ) {
    return {};
  }
  const raw = draft.text.trim();
  if (!raw) {
    return { draft: createInputDraft(selectedModel) };
  }
  let parsed: unknown;
  try {
    parsed = JSON.parse(raw);
  } catch {
    return { error: `Input "${input.name}" is not valid JSON.` };
  }
  if (parsed === null || typeof parsed !== 'object' || Array.isArray(parsed)) {
    return { error: `Input "${input.name}" must be a JSON object.` };
  }
  const next = draftFromObject(selectedModel, parsed as Record<string, unknown>);
  if (next.mode !== 'form') {
    return {
      error: 'The JSON values do not fit the model form. Fix them in the JSON editor.',
    };
  }
  return { draft: next };
}
