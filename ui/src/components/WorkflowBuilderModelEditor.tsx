import type { BuilderDiagnostic } from '../api/workflowBuilderApi';
import {
  diagnosticsForModel,
  modelPathForId,
  uniqueId,
  type WorkflowModel,
  type WorkflowModelField,
} from '../lib/workflowBuilder';
import type { BuilderDraft } from '../api/workflowBuilderApi';
import { BuilderDiagnostics } from './WorkflowBuilderControls';

interface FieldConstraintDefinition {
  key: string;
  label: string;
  numeric: boolean;
}

const constraintsByType: Record<string, FieldConstraintDefinition[]> = {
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

const fieldTypes = [
  'string',
  'integer',
  'number',
  'boolean',
  'array',
  'object',
  'reference',
] as const;

const itemTypes = ['string', 'integer', 'number', 'boolean', 'reference'] as const;

function allowedConstraintKeys(type: string): Set<string> {
  return new Set((constraintsByType[type] ?? []).map((item) => item.key));
}

function filterConstraints(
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

interface WorkflowBuilderModelEditorProps {
  draft: BuilderDraft;
  modelIndex: number;
  diagnostics: readonly BuilderDiagnostic[];
  disabled?: boolean;
  onChange: (draft: BuilderDraft) => void;
  onRemove: () => void;
}

export function WorkflowBuilderModelEditor({
  draft,
  modelIndex,
  diagnostics,
  disabled = false,
  onChange,
  onRemove,
}: WorkflowBuilderModelEditorProps) {
  const model = draft.models[modelIndex];
  const prefix = `builder-model-${modelIndex}`;
  const modelDiagnostics = diagnosticsForModel(diagnostics, model.id);

  const updateModel = (patch: Partial<WorkflowModel>) => {
    onChange({
      ...draft,
      models: draft.models.map((item, index) =>
        index === modelIndex ? { ...item, ...patch } : item,
      ),
    });
  };

  const changeId = (value: string) => {
    const oldPath = model.path;
    const derived = modelPathForId(model.id);
    const nextPath =
      !oldPath.trim() || oldPath === derived ? modelPathForId(value) : oldPath;
    let next: BuilderDraft = {
      ...draft,
      models: draft.models.map((item, index) =>
        index === modelIndex ? { ...item, id: value, path: nextPath } : item,
      ),
    };
    if (nextPath !== oldPath) {
      next = rewriteModelPath(next, oldPath, nextPath);
    }
    onChange(next);
  };

  const changePath = (value: string) => {
    const next = rewriteModelPath(draft, model.path, value);
    onChange({
      ...next,
      models: next.models.map((item, index) =>
        index === modelIndex ? { ...item, path: value } : item,
      ),
    });
  };

  const changeKind = (kind: WorkflowModel['kind']) => {
    if (kind === model.kind) {
      return;
    }
    updateModel({
      kind,
      fields: kind === 'object' ? model.fields : [],
    });
  };

  const updateField = (
    fieldIndex: number,
    patch: Partial<WorkflowModelField>,
  ) => {
    updateModel({
      fields: model.fields.map((field, index) =>
        index === fieldIndex ? { ...field, ...patch } : field,
      ),
    });
  };

  const changeFieldType = (fieldIndex: number, type: string) => {
    const field = model.fields[fieldIndex];
    const next: Partial<WorkflowModelField> = {
      type: type as WorkflowModelField['type'],
      constraints: filterConstraints(type, field.constraints ?? {}),
      model: type === 'reference' ? field.model ?? null : null,
      items:
        type === 'array'
          ? field.items ?? { type: 'string', model: null }
          : null,
    };
    updateField(fieldIndex, next);
  };

  const addField = () => {
    const names = model.fields.map((field) => field.name);
    updateField(model.fields.length, {
      name: uniqueId('field', names),
      type: 'string',
      required: false,
      description: '',
      model: null,
      items: null,
      constraints: {},
    });
  };

  const referenceModels = draft.models
    .filter((item) => item.kind === 'object' && item.path !== model.path)
    .map((item) => item.path)
    .filter(Boolean);

  return (
    <article className="builder-card builder-model" aria-label={`Model ${model.id || modelIndex + 1}`}>
      <div className="builder-card-head">
        <h4>{model.name || model.id || `Model ${modelIndex + 1}`}</h4>
        <button
          type="button"
          className="danger"
          disabled={disabled}
          onClick={onRemove}
          aria-label={`Remove model ${model.id || modelIndex + 1}`}
        >
          Remove model
        </button>
      </div>
      <BuilderDiagnostics diagnostics={modelDiagnostics} />

      <div className="builder-grid">
        <label className="field" htmlFor={`${prefix}-id`}>
          <span>Model id</span>
          <input
            id={`${prefix}-id`}
            disabled={disabled}
            value={model.id}
            onChange={(event) => changeId(event.target.value)}
          />
          <span className="muted small">
            Lowercase slug used to identify this model in the workflow.
          </span>
        </label>
        <label className="field" htmlFor={`${prefix}-name`}>
          <span>Display name</span>
          <input
            id={`${prefix}-name`}
            disabled={disabled}
            value={model.name}
            onChange={(event) => updateModel({ name: event.target.value })}
          />
        </label>
        <label className="field" htmlFor={`${prefix}-version`}>
          <span>Model version</span>
          <input
            id={`${prefix}-version`}
            disabled={disabled}
            value={model.version}
            onChange={(event) => updateModel({ version: event.target.value })}
          />
        </label>
        <label className="field" htmlFor={`${prefix}-kind`}>
          <span>Kind</span>
          <select
            id={`${prefix}-kind`}
            disabled={disabled}
            value={model.kind}
            onChange={(event) =>
              changeKind(event.target.value as WorkflowModel['kind'])
            }
          >
            <option value="text">Text</option>
            <option value="object">Object</option>
            <option value="binary">Binary</option>
          </select>
          <span className="muted small">
            {model.kind === 'text' && 'A plain text value with no fields.'}
            {model.kind === 'object' && 'An object with declared fields.'}
            {model.kind === 'binary' &&
              'An artifact reference. A binary model has no fields.'}
          </span>
        </label>
        <label className="field" htmlFor={`${prefix}-path`}>
          <span>Model file path</span>
          <input
            id={`${prefix}-path`}
            disabled={disabled}
            value={model.path}
            onChange={(event) => changePath(event.target.value)}
          />
          <span className="muted small">
            Package-relative YAML path. The default is models/
            {model.id || 'model'}.yaml.
          </span>
        </label>
        <label className="field" htmlFor={`${prefix}-description`}>
          <span>Description</span>
          <textarea
            id={`${prefix}-description`}
            rows={2}
            disabled={disabled}
            value={model.description}
            onChange={(event) =>
              updateModel({ description: event.target.value })
            }
          />
        </label>
      </div>

      {model.kind === 'object' && (
        <div className="builder-subsection">
          <div className="builder-subsection-head">
            <h5>Fields</h5>
            <button type="button" disabled={disabled} onClick={addField}>
              Add field
            </button>
          </div>
          {model.fields.length === 0 && (
            <p className="muted small">
              Object models need at least one field. Select Add field to start.
            </p>
          )}
          {model.fields.map((field, fieldIndex) => {
            const fieldPrefix = `${prefix}-field-${fieldIndex}`;
            const constraintDefinitions =
              constraintsByType[field.type] ?? [];
            const allowed = allowedConstraintKeys(field.type);
            const extraConstraints = Object.keys(field.constraints ?? {}).filter(
              (key) => !allowed.has(key),
            );
            return (
              <div className="builder-field-card" key={fieldIndex}>
                <div className="builder-card-head">
                  <strong>Field {fieldIndex + 1}</strong>
                  <button
                    type="button"
                    className="danger"
                    disabled={disabled}
                    aria-label={`Remove field ${field.name || fieldIndex + 1}`}
                    onClick={() =>
                      updateModel({
                        fields: model.fields.filter(
                          (_, index) => index !== fieldIndex,
                        ),
                      })
                    }
                  >
                    Remove
                  </button>
                </div>
                <div className="builder-grid">
                  <label className="field" htmlFor={`${fieldPrefix}-name`}>
                    <span>Field name</span>
                    <input
                      id={`${fieldPrefix}-name`}
                      disabled={disabled}
                      value={field.name}
                      onChange={(event) =>
                        updateField(fieldIndex, { name: event.target.value })
                      }
                    />
                  </label>
                  <label className="field" htmlFor={`${fieldPrefix}-type`}>
                    <span>Field type</span>
                    <select
                      id={`${fieldPrefix}-type`}
                      disabled={disabled}
                      value={field.type}
                      onChange={(event) =>
                        changeFieldType(fieldIndex, event.target.value)
                      }
                    >
                      {fieldTypes.map((type) => (
                        <option key={type} value={type}>
                          {type}
                        </option>
                      ))}
                    </select>
                  </label>
                  <label
                    className="field checkbox-field"
                    htmlFor={`${fieldPrefix}-required`}
                  >
                    <input
                      id={`${fieldPrefix}-required`}
                      type="checkbox"
                      disabled={disabled}
                      checked={field.required}
                      onChange={(event) =>
                        updateField(fieldIndex, {
                          required: event.target.checked,
                        })
                      }
                    />
                    <span>Required</span>
                  </label>
                  <label
                    className="field"
                    htmlFor={`${fieldPrefix}-description`}
                  >
                    <span>Field description</span>
                    <input
                      id={`${fieldPrefix}-description`}
                      disabled={disabled}
                      value={field.description ?? ''}
                      onChange={(event) =>
                        updateField(fieldIndex, {
                          description: event.target.value,
                        })
                      }
                    />
                  </label>
                  {field.type === 'reference' && (
                    <label className="field" htmlFor={`${fieldPrefix}-model`}>
                      <span>Reference model</span>
                      <select
                        id={`${fieldPrefix}-model`}
                        disabled={disabled}
                        value={field.model ?? ''}
                        onChange={(event) =>
                          updateField(fieldIndex, {
                            model: event.target.value || null,
                          })
                        }
                      >
                        <option value="">Select a model</option>
                        {referenceModels.map((path) => (
                          <option key={path} value={path}>
                            {path}
                          </option>
                        ))}
                        {field.model && !referenceModels.includes(field.model) && (
                          <option value={field.model}>
                            {field.model} (unavailable)
                          </option>
                        )}
                      </select>
                      <span className="muted small">
                        A reference points to another model file in this
                        package.
                      </span>
                    </label>
                  )}
                  {field.type === 'array' && (
                    <>
                      <label
                        className="field"
                        htmlFor={`${fieldPrefix}-items-type`}
                      >
                        <span>Array item type</span>
                        <select
                          id={`${fieldPrefix}-items-type`}
                          disabled={disabled}
                          value={field.items?.type ?? 'string'}
                          onChange={(event) =>
                            updateField(fieldIndex, {
                              items: {
                                type: event.target.value as NonNullable<
                                  WorkflowModelField['items']
                                >['type'],
                                model:
                                  event.target.value === 'reference'
                                    ? field.items?.model ?? null
                                    : null,
                              },
                            })
                          }
                        >
                          {itemTypes.map((type) => (
                            <option key={type} value={type}>
                              {type}
                            </option>
                          ))}
                        </select>
                      </label>
                      {field.items?.type === 'reference' && (
                        <label
                          className="field"
                          htmlFor={`${fieldPrefix}-items-model`}
                        >
                          <span>Array item reference model</span>
                          <select
                            id={`${fieldPrefix}-items-model`}
                            disabled={disabled}
                            value={field.items.model ?? ''}
                            onChange={(event) =>
                              updateField(fieldIndex, {
                                items: {
                                  type: 'reference',
                                  model: event.target.value || null,
                                },
                              })
                            }
                          >
                            <option value="">Select a model</option>
                            {referenceModels.map((path) => (
                              <option key={path} value={path}>
                                {path}
                              </option>
                            ))}
                            {field.items.model &&
                              !referenceModels.includes(field.items.model) && (
                                <option value={field.items.model}>
                                  {field.items.model} (unavailable)
                                </option>
                              )}
                          </select>
                        </label>
                      )}
                    </>
                  )}
                  {constraintDefinitions.map((definition) => (
                    <label
                      className="field"
                      key={definition.key}
                      htmlFor={`${fieldPrefix}-constraint-${definition.key}`}
                    >
                      <span>{definition.label}</span>
                      <input
                        id={`${fieldPrefix}-constraint-${definition.key}`}
                        type={definition.numeric ? 'number' : 'text'}
                        disabled={disabled}
                        value={field.constraints?.[definition.key] ?? ''}
                        onChange={(event) => {
                          const next = {
                            ...(field.constraints ?? {}),
                          };
                          if (event.target.value.trim() === '') {
                            delete next[definition.key];
                          } else {
                            next[definition.key] = event.target.value;
                          }
                          updateField(fieldIndex, { constraints: next });
                        }}
                      />
                    </label>
                  ))}
                </div>
                {constraintDefinitions.length > 0 && (
                  <p className="muted small">
                    Constraints apply when the runtime validates values for this
                    field.
                  </p>
                )}
                {extraConstraints.length > 0 && (
                  <div className="builder-extra-constraints">
                    <p className="muted small">
                      Constraints not valid for the {field.type} type:
                    </p>
                    <ul className="builder-diagnostics">
                      {extraConstraints.map((key) => (
                        <li key={key}>
                          <code>{key}</code> = {field.constraints[key]}{' '}
                          <button
                            type="button"
                            className="link-button"
                            disabled={disabled}
                            onClick={() => {
                              const next = { ...field.constraints };
                              delete next[key];
                              updateField(fieldIndex, { constraints: next });
                            }}
                          >
                            Remove
                          </button>
                        </li>
                      ))}
                    </ul>
                  </div>
                )}
              </div>
            );
          })}
        </div>
      )}
    </article>
  );
}
