import type { WorkflowDetail } from '../api/client';
import {
  isRecord,
  type WorkflowModel,
  type WorkflowModelField,
} from './workflowInputFields';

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
