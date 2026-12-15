import type { WorkflowDetail } from '../api/client';

export type WorkflowInput = WorkflowDetail['inputs'][number];
export type WorkflowModel = WorkflowDetail['models'][number];
export type WorkflowModelField = WorkflowModel['fields'][number];

export type FieldControl =
  | 'string'
  | 'integer'
  | 'number'
  | 'boolean'
  | 'string-list'
  | 'json';

export type InputDraft =
  | { mode: 'form'; values: Record<string, string>; extras: Record<string, unknown> }
  | { mode: 'json'; text: string }
  | { mode: 'text'; text: string };

export type InputErrorMap = Record<string, string>;

export interface InputValueResult {
  present: boolean;
  value?: unknown;
  error?: string;
  errors?: Record<string, string>;
}

export interface MarkdownMapping {
  value: Record<string, unknown>;
  fields: string[];
  errors: Record<string, string>;
}

export interface UploadObjectMapping {
  value: Record<string, unknown>;
  source: 'json' | 'markdown';
  fields: string[];
  errors?: Record<string, string>;
}

export function findModelByPath(
  selected: WorkflowDetail,
  path: string,
): WorkflowModel | undefined {
  return selected.models.find((model) => model.path === path);
}

export function findInputModel(
  selected: WorkflowDetail,
  inputName: string,
): WorkflowModel | undefined {
  const input = selected.inputs.find((item) => item.name === inputName);
  return input ? findModelByPath(selected, input.model) : undefined;
}

/** Which editor control best fits one model field. */
export function fieldControl(field: WorkflowModelField): FieldControl {
  if (field.type === 'string') {
    return 'string';
  }
  if (field.type === 'integer') {
    return 'integer';
  }
  if (field.type === 'number') {
    return 'number';
  }
  if (field.type === 'boolean') {
    return 'boolean';
  }
  if (
    field.type === 'array' &&
    field.items?.type === 'string' &&
    !field.items.model
  ) {
    return 'string-list';
  }
  return 'json';
}

export function isFormModel(model: WorkflowModel | undefined): boolean {
  return model?.kind === 'object' && model.fields.length > 0;
}

export function createInputDraft(model: WorkflowModel | undefined): InputDraft {
  if (model?.kind === 'text') {
    return { mode: 'text', text: '' };
  }
  if (isFormModel(model)) {
    return { mode: 'form', values: {}, extras: {} };
  }
  return { mode: 'json', text: '' };
}

function cloneValue<T>(value: T): T {
  if (value === undefined) {
    return value;
  }
  return JSON.parse(JSON.stringify(value)) as T;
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
      object[field.name] = /^-?\d+$/.test(text) ? Number(text) : text;
    } else if (control === 'number') {
      const number = Number(text);
      object[field.name] = Number.isFinite(number) ? number : text;
    } else if (control === 'string-list') {
      object[field.name] = (raw ?? '')
        .split(/\r?\n/)
        .map((line) => line.trim())
        .filter(Boolean);
    } else {
      try {
        object[field.name] = JSON.parse(text);
      } catch {
        object[field.name] = text;
      }
    }
  }
  return JSON.stringify(object, null, 2);
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return value !== null && typeof value === 'object' && !Array.isArray(value);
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
    const items = (raw ?? '')
      .split(/\r?\n/)
      .map((line) => line.trim())
      .filter(Boolean);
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
    if (!/^-?\d+$/.test(text) || !Number.isSafeInteger(Number(text))) {
      return { present: false, error: `${field.name} must be an integer.` };
    }
    return { present: true, value: Number(text) };
  }
  if (control === 'number') {
    const number = Number(text);
    if (!Number.isFinite(number)) {
      return { present: false, error: `${field.name} must be a number.` };
    }
    return { present: true, value: number };
  }

  try {
    return { present: true, value: JSON.parse(text) };
  } catch {
    return { present: false, error: `${field.name} is not valid JSON.` };
  }
}

function constraintNumber(
  field: WorkflowModelField,
  key: string,
): number | undefined {
  const raw = field.constraints[key];
  if (raw === undefined) {
    return undefined;
  }
  const number = Number(raw);
  return Number.isFinite(number) ? number : undefined;
}

function addError(
  errors: Record<string, string>,
  path: string,
  suffix: string,
) {
  if (!(path in errors)) {
    errors[path] = `${path || 'value'} ${suffix}`;
  }
}

function validateScalarType(
  type: string,
  value: unknown,
  path: string,
  errors: Record<string, string>,
) {
  if (type === 'string' && typeof value !== 'string') {
    addError(errors, path, 'must be a string.');
  } else if (
    type === 'integer' &&
    (typeof value !== 'number' || !Number.isInteger(value))
  ) {
    addError(errors, path, 'must be an integer.');
  } else if (
    type === 'number' &&
    (typeof value !== 'number' || !Number.isFinite(value))
  ) {
    addError(errors, path, 'must be a number.');
  } else if (type === 'boolean' && typeof value !== 'boolean') {
    addError(errors, path, 'must be a boolean.');
  }
}

function validateFieldValue(
  field: WorkflowModelField,
  value: unknown,
  models: Map<string, WorkflowModel>,
  path: string,
  errors: Record<string, string>,
  visiting: Set<string>,
) {
  if (field.type === 'string') {
    validateScalarType('string', value, path, errors);
    if (typeof value !== 'string') {
      return;
    }
    const min = constraintNumber(field, 'min-length');
    if (min !== undefined && value.length < min) {
      addError(errors, path, `must be at least ${min} characters.`);
    }
    const max = constraintNumber(field, 'max-length');
    if (max !== undefined && value.length > max) {
      addError(errors, path, `must be at most ${max} characters.`);
    }
    const pattern = field.constraints.pattern;
    if (pattern) {
      try {
        if (!new RegExp(pattern).test(value)) {
          addError(errors, path, `does not match pattern '${pattern}'.`);
        }
      } catch {
        // The host remains the source of truth for an invalid package pattern.
      }
    }
    return;
  }

  if (field.type === 'integer' || field.type === 'number') {
    validateScalarType(field.type, value, path, errors);
    if (typeof value !== 'number' || !Number.isFinite(value)) {
      return;
    }
    const min = constraintNumber(field, 'minimum');
    if (min !== undefined && value < min) {
      addError(
        errors,
        path,
        `must be at least ${field.constraints.minimum}.`,
      );
    }
    const max = constraintNumber(field, 'maximum');
    if (max !== undefined && value > max) {
      addError(
        errors,
        path,
        `must be at most ${field.constraints.maximum}.`,
      );
    }
    return;
  }

  if (field.type === 'boolean') {
    validateScalarType('boolean', value, path, errors);
    return;
  }

  if (field.type === 'array') {
    if (!Array.isArray(value)) {
      addError(errors, path, 'must be an array.');
      return;
    }
    const min = constraintNumber(field, 'min-items');
    if (min !== undefined && value.length < min) {
      addError(errors, path, `must have at least ${min} items.`);
    }
    const max = constraintNumber(field, 'max-items');
    if (max !== undefined && value.length > max) {
      addError(errors, path, `must have at most ${max} items.`);
    }
    if (!field.items) {
      return;
    }
    for (let index = 0; index < value.length; index += 1) {
      const itemPath = `${path}[${index}]`;
      if (field.items.type === 'reference') {
        if (!isRecord(value[index])) {
          addError(errors, itemPath, 'must be an object.');
        } else if (field.items.model) {
          const nested = models.get(field.items.model);
          if (nested) {
            validateModelValueAt(
              nested,
              value[index],
              models,
              itemPath,
              errors,
              visiting,
            );
          }
        }
      } else {
        validateScalarType(field.items.type, value[index], itemPath, errors);
      }
    }
    return;
  }

  if (field.type === 'object') {
    if (!isRecord(value)) {
      addError(errors, path, 'must be an object.');
    }
    return;
  }

  if (field.type === 'reference') {
    if (!isRecord(value)) {
      addError(errors, path, 'must be an object.');
    } else if (field.model) {
      const nested = models.get(field.model);
      if (nested) {
        validateModelValueAt(nested, value, models, path, errors, visiting);
      }
    }
  }
}

function validateModelValueAt(
  model: WorkflowModel,
  value: unknown,
  models: Map<string, WorkflowModel>,
  path: string,
  errors: Record<string, string>,
  visiting: Set<string>,
) {
  if (visiting.has(model.path)) {
    return;
  }
  visiting.add(model.path);
  try {
    if (model.kind === 'text') {
      if (typeof value !== 'string') {
        addError(errors, path, 'must be text.');
      }
      return;
    }
    if (!isRecord(value)) {
      addError(errors, path, 'must be an object.');
      return;
    }
    for (const field of model.fields) {
      const fieldPath = path ? `${path}.${field.name}` : field.name;
      if (
        !(field.name in value) ||
        value[field.name] === null ||
        value[field.name] === undefined
      ) {
        if (field.required) {
          addError(errors, fieldPath, 'is required.');
        }
        continue;
      }
      validateFieldValue(
        field,
        value[field.name],
        models,
        fieldPath,
        errors,
        visiting,
      );
    }
  } finally {
    visiting.delete(model.path);
  }
}

/** Validate one JSON value against a package model. */
export function validateModelValue(
  selected: WorkflowDetail,
  model: WorkflowModel,
  value: unknown,
): Record<string, string> {
  const models = new Map(selected.models.map((item) => [item.path, item]));
  const errors: Record<string, string> = {};
  validateModelValueAt(model, value, models, '', errors, new Set());
  return errors;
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
    let parsed: unknown;
    try {
      parsed = JSON.parse(raw);
    } catch {
      return {
        present: false,
        error: `Input "${input.name}" is not valid JSON.`,
      };
    }
    if (model?.kind === 'object' && !isRecord(parsed)) {
      return {
        present: false,
        error: `Input "${input.name}" must be a JSON object.`,
      };
    }
    if (model?.kind === 'binary' && !isRecord(parsed)) {
      return {
        present: false,
        error: `Input "${input.name}" must be a JSON object with an artifact reference.`,
      };
    }
    if (model?.kind === 'text' && typeof parsed !== 'string') {
      return {
        present: false,
        error: `Input "${input.name}" must be a JSON string.`,
      };
    }
    if (model && model.kind !== 'binary') {
      const errors = validateModelValue(selected, model, parsed);
      if (Object.keys(errors).length > 0) {
        return { present: false, errors };
      }
    }
    return { present: true, value: parsed };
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

interface MarkdownBlock {
  level: number;
  title: string;
  lines: string[];
}

const HEADING_PATTERN = /^(#{1,6})[ \t]+(.+?)[ \t]*#*[ \t]*$/;
const LABEL_PATTERN =
  /^\s*(?:[-*+]\s+)?(?:\*\*|__)?([A-Za-z][A-Za-z0-9 _-]{0,80}?)(?:\*\*|__)?\s*:\s*(.*)$/;
const BULLET_PATTERN = /^\s*(?:[-*+]|\d+[.)])\s+(.+)$/;

function normalizeLabel(value: string): string {
  return value.toLowerCase().replace(/[^a-z0-9]/g, '');
}

function parseBlocks(markdown: string): {
  preamble: string[];
  blocks: MarkdownBlock[];
} {
  const lines = markdown
    .replace(/^\uFEFF/, '')
    .replace(/\r\n?/g, '\n')
    .split('\n');
  const preamble: string[] = [];
  const blocks: MarkdownBlock[] = [];
  let current: MarkdownBlock | null = null;
  for (const line of lines) {
    const heading = HEADING_PATTERN.exec(line.trim());
    if (heading) {
      if (current) {
        blocks.push(current);
      }
      current = {
        level: heading[1].length,
        title: heading[2].trim(),
        lines: [],
      };
    } else if (current) {
      current.lines.push(line);
    } else {
      preamble.push(line);
    }
  }
  if (current) {
    blocks.push(current);
  }
  return { preamble, blocks };
}

function parseBoolean(text: string): boolean | undefined {
  const value = text.trim().toLowerCase();
  if (['true', 'yes', 'y', '1', 'on'].includes(value)) {
    return true;
  }
  if (['false', 'no', 'n', '0', 'off'].includes(value)) {
    return false;
  }
  return undefined;
}

function parseNumber(text: string, integer: boolean): number | undefined {
  const value = Number(text.trim());
  if (!Number.isFinite(value) || (integer && !Number.isInteger(value))) {
    return undefined;
  }
  return value;
}

function parseBlockValue(
  field: WorkflowModelField,
  lines: string[],
): unknown {
  const control = fieldControl(field);
  if (control === 'string-list') {
    const bullets = lines
      .map((line) => BULLET_PATTERN.exec(line))
      .filter((match): match is RegExpExecArray => match !== null)
      .map((match) => match[1].replace(/^\[[ xX]\]\s+/, '').trim())
      .filter(Boolean);
    const items =
      bullets.length > 0
        ? bullets
        : lines.map((line) => line.trim()).filter(Boolean);
    return items.length > 0 ? items : undefined;
  }

  const text = lines.join('\n').trim();
  if (!text) {
    return undefined;
  }
  if (control === 'string') {
    return text;
  }
  if (control === 'integer' || control === 'number') {
    return parseNumber(text, control === 'integer');
  }
  if (control === 'boolean') {
    return parseBoolean(text);
  }
  try {
    return JSON.parse(text);
  } catch {
    return undefined;
  }
}

function parseLabelValue(
  field: WorkflowModelField,
  raw: string,
): unknown {
  const control = fieldControl(field);
  const text = raw.trim();
  if (!text) {
    return undefined;
  }
  if (control === 'string') {
    return text;
  }
  if (control === 'integer' || control === 'number') {
    return parseNumber(text, control === 'integer');
  }
  if (control === 'boolean') {
    return parseBoolean(text);
  }
  if (control === 'string-list') {
    const items = text
      .split(',')
      .map((item) => item.trim())
      .filter(Boolean);
    return items.length > 0 ? items : undefined;
  }
  try {
    return JSON.parse(text);
  } catch {
    return undefined;
  }
}

/**
 * Map a markdown brief into object fields using the model metadata: headings or
 * `Field: value` lines that match a field name, bullets for text arrays, and a
 * leading level-one heading for a title or the only remaining required text.
 */
export function mapMarkdownBrief(
  model: WorkflowModel,
  markdown: string,
): MarkdownMapping {
  const value: Record<string, unknown> = {};
  const fields: string[] = [];
  const errors: Record<string, string> = {};
  const fieldsByName = new Map<string, WorkflowModelField>();
  for (const field of model.fields) {
    fieldsByName.set(normalizeLabel(field.name), field);
  }
  const setValue = (
    field: WorkflowModelField,
    entry: unknown,
    raw: string | undefined,
  ) => {
    if (field.name in value) {
      return;
    }
    if (entry === undefined) {
      const control = fieldControl(field);
      if (
        raw?.trim() &&
        (control === 'integer' || control === 'number' || control === 'boolean')
      ) {
        errors[field.name] =
          control === 'boolean'
            ? `${field.name} is not a valid boolean.`
            : `${field.name} is not a valid number.`;
      }
      return;
    }
    value[field.name] = entry;
    fields.push(field.name);
  };

  const { preamble, blocks } = parseBlocks(markdown);
  const matchedBlocks = new Set<number>();
  blocks.forEach((block, index) => {
    let field: WorkflowModelField | undefined;
    let inlineValue: string | undefined;
    const colon = block.title.indexOf(':');
    if (colon > 0) {
      const candidate = fieldsByName.get(
        normalizeLabel(block.title.slice(0, colon)),
      );
      if (candidate && !(candidate.name in value)) {
        field = candidate;
        inlineValue = block.title.slice(colon + 1).trim();
      }
    }
    if (!field) {
      const candidate = fieldsByName.get(normalizeLabel(block.title));
      if (candidate && !(candidate.name in value)) {
        field = candidate;
      }
    }
    if (!field) {
      return;
    }
    matchedBlocks.add(index);
    const lines = inlineValue ? [inlineValue, ...block.lines] : block.lines;
    setValue(field, parseBlockValue(field, lines), lines.join('\n'));
  });

  const scanLabels = (lines: string[]) => {
    for (const line of lines) {
      const match = LABEL_PATTERN.exec(line);
      if (!match) {
        continue;
      }
      const field = fieldsByName.get(normalizeLabel(match[1]));
      if (!field || field.name in value) {
        continue;
      }
      setValue(field, parseLabelValue(field, match[2]), match[2]);
    }
  };
  scanLabels(preamble);
  for (const block of blocks) {
    scanLabels(block.lines);
  }

  if (fields.length === 0 && model.fields.length === 1) {
    const only = model.fields[0];
    if (fieldControl(only) === 'string') {
      const text = markdown.trim();
      if (text) {
        setValue(only, text, text);
      }
      return { value, fields, errors };
    }
  }

  if (!matchedBlocks.has(0) && blocks[0]?.level === 1) {
    const first = blocks[0];
    const remainingRequiredStrings = () =>
      model.fields.filter(
        (field) =>
          fieldControl(field) === 'string' &&
          field.required &&
          !(field.name in value),
      );
    const titleField = model.fields.find(
      (field) =>
        field.name.toLowerCase() === 'title' &&
        fieldControl(field) === 'string' &&
        !(field.name in value),
    );
    const heading = first.title.trim();
    if (heading) {
      if (titleField) {
        setValue(titleField, heading, heading);
      } else {
        const remaining = remainingRequiredStrings();
        if (remaining.length === 1) {
          setValue(remaining[0], heading, heading);
        }
      }
    }
    const body = first.lines.join('\n').trim();
    if (body) {
      const remaining = remainingRequiredStrings();
      if (remaining.length === 1) {
        setValue(remaining[0], body, body);
      }
    }
  }

  return { value, fields, errors };
}

/** Read an uploaded object file as JSON, or map a markdown brief to fields. */
export function objectFromUpload(
  selected: WorkflowDetail,
  inputName: string,
  text: string,
): UploadObjectMapping | { error: string } {
  let parsed: unknown;
  let parsedJson = false;
  try {
    parsed = JSON.parse(text);
    parsedJson = true;
  } catch {
    parsedJson = false;
  }
  if (parsedJson) {
    if (!isRecord(parsed)) {
      return {
        error: `The uploaded file must contain a JSON object for the "${inputName}" input.`,
      };
    }
    return { value: parsed, source: 'json', fields: [] };
  }

  const model = findInputModel(selected, inputName);
  if (model?.kind === 'object') {
    const mapping = mapMarkdownBrief(model, text);
    if (mapping.fields.length > 0) {
      return {
        value: mapping.value,
        source: 'markdown',
        fields: mapping.fields,
        errors: mapping.errors,
      };
    }
    if (Object.keys(mapping.errors).length > 0) {
      return { error: Object.values(mapping.errors).join(' ') };
    }
    if (model.fields.length > 0) {
      return {
        error:
          `The uploaded markdown did not match any fields for the "${inputName}" input. ` +
          `Use headings or "Field: value" lines named like: ${model.fields
            .map((field) => field.name)
            .join(', ')}.`,
      };
    }
  }
  return {
    error:
      `The uploaded file is not valid JSON for the "${inputName}" input. Add a JSON file ` +
      'or enter the JSON value directly.',
  };
}
