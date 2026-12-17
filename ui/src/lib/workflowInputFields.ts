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

export function isRecord(value: unknown): value is Record<string, unknown> {
  return value !== null && typeof value === 'object' && !Array.isArray(value);
}

export function cloneValue<T>(value: T): T {
  if (value === undefined) {
    return value;
  }
  return JSON.parse(JSON.stringify(value)) as T;
}

/** Split a textarea value into trimmed, non-empty lines. */
export function parseStringListLines(raw: string): string[] {
  return raw
    .split(/\r?\n/)
    .map((line) => line.trim())
    .filter(Boolean);
}

/** Split a comma-separated label value into trimmed, non-empty items. */
export function parseStringListComma(text: string): string[] {
  return text
    .split(',')
    .map((item) => item.trim())
    .filter(Boolean);
}

/** Parse a form integer string; safe mode rejects values outside safe integers. */
export function parseIntegerText(
  text: string,
  options: { safe?: boolean } = {},
): number | undefined {
  if (!/^-?\d+$/.test(text)) {
    return undefined;
  }
  const value = Number(text);
  if (options.safe && !Number.isSafeInteger(value)) {
    return undefined;
  }
  return value;
}

/** Parse a finite number from a form or markdown string. */
export function parseFiniteNumberText(text: string): number | undefined {
  const value = Number(text);
  return Number.isFinite(value) ? value : undefined;
}

/** Parse a markdown number, optionally requiring an integer. */
export function parseMarkdownNumber(
  text: string,
  integer: boolean,
): number | undefined {
  const value = parseFiniteNumberText(text.trim());
  if (value === undefined || (integer && !Number.isInteger(value))) {
    return undefined;
  }
  return value;
}

/** Parse common markdown boolean spellings. */
export function parseBooleanText(text: string): boolean | undefined {
  const value = text.trim().toLowerCase();
  if (['true', 'yes', 'y', '1', 'on'].includes(value)) {
    return true;
  }
  if (['false', 'no', 'n', '0', 'off'].includes(value)) {
    return false;
  }
  return undefined;
}

export type ParsedJson =
  | { ok: true; value: unknown }
  | { ok: false };

/** Parse JSON text without throwing. */
export function parseJsonText(text: string): ParsedJson {
  try {
    return { ok: true, value: JSON.parse(text) };
  } catch {
    return { ok: false };
  }
}
