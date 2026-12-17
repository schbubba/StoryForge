import type { WorkflowDetail } from '../api/client';
import {
  cloneValue,
  fieldControl,
  findInputModel,
  findModelByPath,
  isFormModel,
  isRecord,
  parseFiniteNumberText,
  parseIntegerText,
  parseJsonText,
  parseStringListLines,
  type InputDraft,
  type InputErrorMap,
  type InputValueResult,
  type WorkflowInput,
  type WorkflowModel,
  type WorkflowModelField,
} from './workflowInputFields';
import { validateModelValue } from './workflowInputValidation';

export {
  fieldControl,
  findInputModel,
  findModelByPath,
  isFormModel,
} from './workflowInputFields';
export type {
  FieldControl,
  InputDraft,
  InputErrorMap,
  InputValueResult,
  WorkflowInput,
  WorkflowModel,
  WorkflowModelField,
} from './workflowInputFields';
export { validateModelValue } from './workflowInputValidation';
export { mapMarkdownBrief, objectFromUpload } from './workflowInputMarkdown';
export type {
  MarkdownMapping,
  UploadObjectMapping,
} from './workflowInputMarkdown';

export function createInputDraft(model: WorkflowModel | undefined): InputDraft {
  if (model?.kind === 'text') {
    return { mode: 'text', text: '' };
  }
  if (isFormModel(model)) {
    return { mode: 'form', values: {}, extras: {} };
  }
  return { mode: 'json', text: '' };
}

function fitsFormControl(field: WorkflowModelField, value: unknown): boolean {
  const control = fieldControl(field);
  if (control === 'string') {
    return typeof value === 'string';
  }
  if (control === 'integer') {
    return typeof value === 'number' && Number.isInteger(value);
  }
  if (control === 'number') {
    return typeof value === 'number' && Number.isFinite(value);
  }
  if (control === 'boolean') {
    return typeof value === 'boolean';
  }
  if (control === 'string-list') {
    return Array.isArray(value) && value.every((item) => typeof item === 'string');
  }
  return true;
}

/** Build a form draft from an object value and keep unknown keys. */
export function draftFromObject(
  model: WorkflowModel | undefined,
  value: Record<string, unknown>,
): InputDraft {
  if (!isFormModel(model) || !model) {
    return { mode: 'json', text: JSON.stringify(value, null, 2) };
  }
  for (const field of model.fields) {
    if (field.name in value && !fitsFormControl(field, value[field.name])) {
      // Keep the original JSON types instead of coercing them into form strings.
      return { mode: 'json', text: JSON.stringify(value, null, 2) };
    }
  }
  const values: Record<string, string> = {};
  const extras: Record<string, unknown> = {};
  const fieldNames = new Set(model.fields.map((field) => field.name));
  for (const [key, entry] of Object.entries(value)) {
    if (!fieldNames.has(key)) {
      extras[key] = cloneValue(entry);
    }
  }
  for (const field of model.fields) {
    if (!(field.name in value)) {
      continue;
    }
    const entry = value[field.name];
    const control = fieldControl(field);
    if (control === 'string' || control === 'integer' || control === 'number') {
      values[field.name] =
        typeof entry === 'string' ? entry : String(entry ?? '');
    } else if (control === 'boolean') {
      values[field.name] =
        typeof entry === 'boolean' ? String(entry) : String(entry ?? '');
    } else if (control === 'string-list') {
      if (Array.isArray(entry) && entry.length === 0) {
        // A blank textarea cannot tell an empty list from a missing field.
        extras[field.name] = [];
        continue;
      }
      values[field.name] = Array.isArray(entry)
        ? entry.map((item) => String(item)).join('\n')
        : String(entry ?? '');
    } else {
      values[field.name] =
        typeof entry === 'string' ? entry : JSON.stringify(entry, null, 2);
    }
  }
  return { mode: 'form', values, extras };
}

/** Serialize a form draft for the advanced JSON editor. */
export function formDraftToJsonText(
  model: WorkflowModel,
  draft: Extract<InputDraft, { mode: 'form' }>,
): string {
  const object: Record<string, unknown> = cloneValue(draft.extras);
  for (const field of model.fields) {
    const raw = draft.values[field.name];
    const control = fieldControl(field);
    if (control === 'boolean') {
      if (raw !== undefined) {
        object[field.name] = raw === 'true';
      }
      continue;
    }
    const text = (raw ?? '').trim();
    if (!text) {
      continue;
    }
    if (control === 'string') {
      object[field.name] = text;
    } else if (control === 'integer') {
      object[field.name] = parseIntegerText(text) ?? text;
    } else if (control === 'number') {
      object[field.name] = parseFiniteNumberText(text) ?? text;
    } else if (control === 'string-list') {
      object[field.name] = parseStringListLines(raw ?? '');
    } else {
      const parsed = parseJsonText(text);
      object[field.name] = parsed.ok ? parsed.value : text;
    }
  }
  return JSON.stringify(object, null, 2);
}

function convertFormField(
  field: WorkflowModelField,
  raw: string | undefined,
): { present: boolean; value?: unknown; error?: string } {
  const control = fieldControl(field);
  if (control === 'boolean') {
    if (raw === undefined) {
      return { present: false };
    }
    return { present: true, value: raw === 'true' };
  }
  if (control === 'string-list') {
    const items = parseStringListLines(raw ?? '');
    return items.length > 0
      ? { present: true, value: items }
      : { present: false };
  }

  const text = (raw ?? '').trim();
  if (!text) {
    return { present: false };
  }
  if (control === 'string') {
    return { present: true, value: text };
  }
  if (control === 'integer') {
    const value = parseIntegerText(text, { safe: true });
    if (value === undefined) {
      return { present: false, error: `${field.name} must be an integer.` };
    }
    return { present: true, value };
  }
  if (control === 'number') {
    const value = parseFiniteNumberText(text);
    if (value === undefined) {
      return { present: false, error: `${field.name} must be a number.` };
    }
    return { present: true, value };
  }
  const parsed = parseJsonText(text);
  return parsed.ok
    ? { present: true, value: parsed.value }
    : { present: false, error: `${field.name} is not valid JSON.` };
}

/** Convert one input draft to the JSON value sent with a run start. */
export function inputDraftToValue(
  selected: WorkflowDetail,
  input: WorkflowInput,
  draft: InputDraft,
): InputValueResult {
  const model = findModelByPath(selected, input.model);
  if (draft.mode === 'text') {
    if (!draft.text.trim()) {
      return input.required
        ? { present: false, error: `Input "${input.name}" is required.` }
        : { present: false };
    }
    return { present: true, value: draft.text };
  }

  if (draft.mode === 'json') {
    const raw = draft.text.trim();
    if (!raw) {
      return input.required
        ? { present: false, error: `Input "${input.name}" is required.` }
        : { present: false };
    }
    const parsed = parseJsonText(raw);
    if (!parsed.ok) {
      return {
        present: false,
        error: `Input "${input.name}" is not valid JSON.`,
      };
    }
    if (model?.kind === 'object' && !isRecord(parsed.value)) {
      return {
        present: false,
        error: `Input "${input.name}" must be a JSON object.`,
      };
    }
    if (model?.kind === 'binary' && !isRecord(parsed.value)) {
      return {
        present: false,
        error: `Input "${input.name}" must be a JSON object with an artifact reference.`,
      };
    }
    if (model?.kind === 'text' && typeof parsed.value !== 'string') {
      return {
        present: false,
        error: `Input "${input.name}" must be a JSON string.`,
      };
    }
    if (model && model.kind !== 'binary') {
      const errors = validateModelValue(selected, model, parsed.value);
      if (Object.keys(errors).length > 0) {
        return { present: false, errors };
      }
    }
    return { present: true, value: parsed.value };
  }

  if (!model || model.kind !== 'object') {
    return {
      present: false,
      error: `Input "${input.name}" does not have an editable model form.`,
    };
  }
  const object: Record<string, unknown> = cloneValue(draft.extras);
  const errors: Record<string, string> = {};
  for (const field of model.fields) {
    const converted = convertFormField(field, draft.values[field.name]);
    if (converted.error) {
      errors[field.name] = converted.error;
    } else if (converted.present) {
      object[field.name] = converted.value;
    }
  }
  const validation = validateModelValue(selected, model, object);
  for (const [path, message] of Object.entries(validation)) {
    if (path === '' || !(path in errors)) {
      errors[path] = message;
    }
  }
  if (Object.keys(errors).length > 0) {
    return { present: false, errors };
  }
  return { present: true, value: object };
}

/** Map host validation text back to input-level or field-level errors. */
export function serverInputErrors(
  message: string,
  selected: WorkflowDetail,
): InputErrorMap {
  const result: InputErrorMap = {};
  const detailed = /Workflow input '([^']+)': '([^']+)' (.+)/.exec(message);
  if (detailed) {
    const inputName = detailed[1];
    const path = detailed[2];
    const suffix = detailed[3];
    const top = path.split(/[.[]/)[0];
    const model = findInputModel(selected, inputName);
    if (model?.fields.some((field) => field.name === top)) {
      result[`${inputName}.${top}`] = `${path} ${suffix}`;
    } else {
      result[inputName] = message;
    }
    return result;
  }
  const missing = /Workflow input '([^']+)' is required/.exec(message);
  if (missing) {
    result[missing[1]] = message;
  }
  return result;
}
