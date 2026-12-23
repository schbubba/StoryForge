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
import { WorkflowModelEditorField } from './WorkflowModelEditorField';
import { filterConstraints, rewriteModelPath } from './workflowModelEditorUtils';

export { rewriteModelPath };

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
      model: type === 'reference' ? (field.model ?? null) : null,
      items:
        type === 'array'
          ? (field.items ?? { type: 'string', model: null })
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
    <article
      className="builder-card builder-model"
      aria-label={`Model ${model.id || modelIndex + 1}`}
    >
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
          {model.fields.map((field, fieldIndex) => (
            <WorkflowModelEditorField
              key={fieldIndex}
              field={field}
              fieldIndex={fieldIndex}
              fieldPrefix={`${prefix}-field-${fieldIndex}`}
              disabled={disabled}
              referenceModels={referenceModels}
              onUpdateField={updateField}
              onChangeFieldType={changeFieldType}
              onRemove={() =>
                updateModel({
                  fields: model.fields.filter(
                    (_, index) => index !== fieldIndex,
                  ),
                })
              }
            />
          ))}
        </div>
      )}
    </article>
  );
}
