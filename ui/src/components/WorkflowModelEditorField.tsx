import type { WorkflowModelField } from '../lib/workflowBuilder';
import {
  allowedConstraintKeys,
  constraintsByType,
  fieldTypes,
  itemTypes,
} from './workflowModelEditorUtils';

interface WorkflowModelEditorFieldProps {
  field: WorkflowModelField;
  fieldIndex: number;
  fieldPrefix: string;
  disabled: boolean;
  referenceModels: string[];
  onUpdateField: (
    fieldIndex: number,
    patch: Partial<WorkflowModelField>,
  ) => void;
  onChangeFieldType: (fieldIndex: number, type: string) => void;
  onRemove: () => void;
}

export function WorkflowModelEditorField({
  field,
  fieldIndex,
  fieldPrefix,
  disabled,
  referenceModels,
  onUpdateField,
  onChangeFieldType,
  onRemove,
}: WorkflowModelEditorFieldProps) {
  const constraintDefinitions = constraintsByType[field.type] ?? [];
  const allowed = allowedConstraintKeys(field.type);
  const extraConstraints = Object.keys(field.constraints ?? {}).filter(
    (key) => !allowed.has(key),
  );

  return (
    <div className="builder-field-card">
      <div className="builder-card-head">
        <strong>Field {fieldIndex + 1}</strong>
        <button
          type="button"
          className="danger"
          disabled={disabled}
          aria-label={`Remove field ${field.name || fieldIndex + 1}`}
          onClick={onRemove}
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
              onUpdateField(fieldIndex, { name: event.target.value })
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
              onChangeFieldType(fieldIndex, event.target.value)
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
              onUpdateField(fieldIndex, {
                required: event.target.checked,
              })
            }
          />
          <span>Required</span>
        </label>
        <label className="field" htmlFor={`${fieldPrefix}-description`}>
          <span>Field description</span>
          <input
            id={`${fieldPrefix}-description`}
            disabled={disabled}
            value={field.description ?? ''}
            onChange={(event) =>
              onUpdateField(fieldIndex, {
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
                onUpdateField(fieldIndex, {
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
              A reference points to another model file in this package.
            </span>
          </label>
        )}
        {field.type === 'array' && (
          <>
            <label className="field" htmlFor={`${fieldPrefix}-items-type`}>
              <span>Array item type</span>
              <select
                id={`${fieldPrefix}-items-type`}
                disabled={disabled}
                value={field.items?.type ?? 'string'}
                onChange={(event) =>
                  onUpdateField(fieldIndex, {
                    items: {
                      type: event.target.value as NonNullable<
                        WorkflowModelField['items']
                      >['type'],
                      model:
                        event.target.value === 'reference'
                          ? (field.items?.model ?? null)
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
                    onUpdateField(fieldIndex, {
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
                onUpdateField(fieldIndex, { constraints: next });
              }}
            />
          </label>
        ))}
      </div>
      {constraintDefinitions.length > 0 && (
        <p className="muted small">
          Constraints apply when the runtime validates values for this field.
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
                    onUpdateField(fieldIndex, { constraints: next });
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
}
