import type { BuilderDraft } from '../../api/workflowBuilderApi';
import {
  addInput,
  changeInputModel,
  removeInput,
  renameInput,
  updateInput,
} from './draftOperations';

interface BuilderInputsSectionProps {
  draft: BuilderDraft;
  disabled: boolean;
  applyDraft: (next: BuilderDraft) => void;
}

export function BuilderInputsSection({
  draft,
  disabled,
  applyDraft,
}: BuilderInputsSectionProps) {
  return (
    <section className="builder-section" aria-label="Workflow inputs">
      <div className="builder-card">
        <div className="builder-card-head">
          <h3>Inputs</h3>
          <button
            type="button"
            disabled={disabled}
            onClick={() => applyDraft(addInput(draft))}
          >
            Add input
          </button>
        </div>
        <p className="muted small">
          Inputs are values supplied when a run starts. Each input
          names a model in this package.
        </p>
        {draft.inputs.length === 0 && (
          <p className="muted small">This workflow has no inputs.</p>
        )}
        {draft.inputs.map((input, index) => {
          const idPrefix = `builder-input-${index}`;
          return (
            <div className="builder-connection" key={index}>
              <div className="builder-grid">
                <label className="field" htmlFor={`${idPrefix}-name`}>
                  <span>Input name</span>
                  <input
                    id={`${idPrefix}-name`}
                    disabled={disabled}
                    value={input.name}
                    onChange={(event) =>
                      applyDraft(
                        renameInput(draft, index, event.target.value),
                      )
                    }
                  />
                </label>
                <label className="field" htmlFor={`${idPrefix}-model`}>
                  <span>Input model</span>
                  <select
                    id={`${idPrefix}-model`}
                    disabled={disabled}
                    value={input.model}
                    onChange={(event) =>
                      applyDraft(
                        changeInputModel(draft, index, event.target.value),
                      )
                    }
                  >
                    <option value="">Select a model</option>
                    {draft.models.map((model) => (
                      <option key={model.path} value={model.path}>
                        {model.id} — {model.kind} ({model.path})
                      </option>
                    ))}
                    {input.model &&
                      !draft.models.some(
                        (model) => model.path === input.model,
                      ) && (
                        <option value={input.model}>
                          {input.model} (missing)
                        </option>
                      )}
                  </select>
                </label>
                <label
                  className="field checkbox-field"
                  htmlFor={`${idPrefix}-required`}
                >
                  <input
                    id={`${idPrefix}-required`}
                    type="checkbox"
                    disabled={disabled}
                    checked={input.required}
                    onChange={(event) =>
                      applyDraft(
                        updateInput(draft, index, {
                          required: event.target.checked,
                        }),
                      )
                    }
                  />
                  <span>Required at run start</span>
                </label>
                <label
                  className="field"
                  htmlFor={`${idPrefix}-description`}
                >
                  <span>Input description</span>
                  <input
                    id={`${idPrefix}-description`}
                    disabled={disabled}
                    value={input.description ?? ''}
                    onChange={(event) =>
                      applyDraft(
                        updateInput(draft, index, {
                          description: event.target.value,
                        }),
                      )
                    }
                  />
                </label>
              </div>
              <div className="actions">
                <button
                  type="button"
                  className="danger"
                  disabled={disabled}
                  onClick={() => applyDraft(removeInput(draft, index))}
                >
                  Remove input {input.name}
                </button>
              </div>
            </div>
          );
        })}
      </div>
    </section>
  );
}
