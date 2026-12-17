import type { WorkflowDetail } from '../api/client';
import {
  fieldControl,
  findInputModel,
  isRecord,
  parseBooleanText,
  parseJsonText,
  parseMarkdownNumber,
  parseStringListComma,
  parseStringListLines,
  type WorkflowModel,
  type WorkflowModelField,
} from './workflowInputFields';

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
        : parseStringListLines(lines.join('\n'));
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
    return parseMarkdownNumber(text, control === 'integer');
  }
  if (control === 'boolean') {
    return parseBooleanText(text);
  }
  const parsed = parseJsonText(text);
  return parsed.ok ? parsed.value : undefined;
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
    return parseMarkdownNumber(text, control === 'integer');
  }
  if (control === 'boolean') {
    return parseBooleanText(text);
  }
  if (control === 'string-list') {
    const items = parseStringListComma(text);
    return items.length > 0 ? items : undefined;
  }
  const parsed = parseJsonText(text);
  return parsed.ok ? parsed.value : undefined;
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
