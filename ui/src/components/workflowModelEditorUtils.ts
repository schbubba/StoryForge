import type { BuilderDraft } from '../api/workflowBuilderApi';

export interface FieldConstraintDefinition {
  key: string;
  label: string;
  numeric: boolean;
}

export const constraintsByType: Record<string, FieldConstraintDefinition[]> = {
  string: [
    { key: 'min-length', label: 'Minimum length', numeric: true },
    { key: 'max-length', label: 'Maximum length', numeric: true },
    { key: 'pattern', label: 'Pattern', numeric: false },
  ],
  integer: [
    { key: 'minimum', label: 'Minimum value', numeric: true },
    { key: 'maximum', label: 'Maximum value', numeric: true },
  ],
  number: [
    { key: 'minimum', label: 'Minimum value', numeric: true },
    { key: 'maximum', label: 'Maximum value', numeric: true },
  ],
  array: [
    { key: 'min-items', label: 'Minimum items', numeric: true },
    { key: 'max-items', label: 'Maximum items', numeric: true },
  ],
};

export const fieldTypes = [
  'string',
  'integer',
  'number',
  'boolean',
  'array',
  'object',
  'reference',
] as const;

export const itemTypes = ['string', 'integer', 'number', 'boolean', 'reference'] as const;

export function allowedConstraintKeys(type: string): Set<string> {
  return new Set((constraintsByType[type] ?? []).map((item) => item.key));
}

export function filterConstraints(
  type: string,
  constraints: Record<string, string>,
): Record<string, string> {
  const allowed = allowedConstraintKeys(type);
  return Object.fromEntries(
    Object.entries(constraints).filter(([key]) => allowed.has(key)),
  );
}

export function rewriteModelPath(
  draft: BuilderDraft,
  from: string,
  to: string,
): BuilderDraft {
  if (!from || from === to) {
    return draft;
  }
  return {
    ...draft,
    models: draft.models.map((model) => ({
      ...model,
      fields: model.fields.map((field) => ({
        ...field,
        model: field.model === from ? to : field.model,
        items: field.items
          ? {
              ...field.items,
              model: field.items.model === from ? to : field.items.model,
            }
          : field.items,
      })),
    })),
    inputs: draft.inputs.map((input) => ({
      ...input,
      model: input.model === from ? to : input.model,
    })),
    outputs: draft.outputs.map((output) => ({
      ...output,
      model: output.model === from ? to : output.model,
    })),
    steps: draft.steps.map((step) => ({
      ...step,
      inputs: step.inputs.map((input) => ({
        ...input,
        model: input.model === from ? to : input.model,
      })),
      outputs: step.outputs.map((output) => ({
        ...output,
        model: output.model === from ? to : output.model,
      })),
    })),
  };
}
