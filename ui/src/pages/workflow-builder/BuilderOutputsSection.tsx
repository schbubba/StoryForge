import type { BuilderDraft } from '../../api/workflowBuilderApi';
import {
  addOutput,
  removeOutput,
  renameOutput,
  updateOutputModel,
  updateOutputSource,
} from './draftOperations';

interface BuilderOutputsSectionProps {
  draft: BuilderDraft;
  disabled: boolean;
  applyDraft: (next: BuilderDraft) => void;
}

export function BuilderOutputsSection({
  draft,
  disabled,
  applyDraft,
}: BuilderOutputsSectionProps) {
  return (
    <section className="builder-section" aria-label="Final outputs">
      <div className="builder-card">
        <div className="builder-card-head">
          <h3>Final outputs</h3>
          <button
            type="button"
            disabled={disabled}
            onClick={() => applyDraft(addOutput(draft))}
          >
            Add output
          </button>
        </div>
        <p className="muted small">
          Final outputs expose a step output as a workflow result.
          Outputs need schema storyforge.workflow/v2 and a non-empty
          list for publish.
        </p>
        {draft.schema === 'storyforge.workflow/v1' &&
          draft.outputs.length > 0 && (
            <div className="notice notice-warning">
              <p>
                Final outputs require storyforge.workflow/v2. Change
                the workflow schema or remove the outputs.
              </p>
            </div>
          )}
        {draft.outputs.length === 0 && (
          <p className="muted small">
            This workflow has no final outputs. Publishing warns
            until you add at least one.
          </p>
        )}
        {draft.outputs.map((output, index) => {
          const idPrefix = `builder-output-${index}`;
          const options = draft.steps.flatMap((step) =>
            step.outputs.map((stepOutput) => ({
              value: `${step.id}.${stepOutput.name}`,
              label: `${step.id}.${stepOutput.name}`,
              model: stepOutput.model,
            })),
          );
          const fromOption = options.find(
            (option) => option.value === output.from,
          );
          return (
            <div className="builder-connection" key={index}>
              <div className="builder-grid">
                <label className="field" htmlFor={`${idPrefix}-name`}>
                  <span>Output name</span>
                  <input
                    id={`${idPrefix}-name`}
                    disabled={disabled}
                    value={output.name}
                    onChange={(event) =>
                      applyDraft(
                        renameOutput(draft, index, event.target.value),
                      )
                    }
                  />
                </label>
                <label className="field" htmlFor={`${idPrefix}-from`}>
                  <span>Reads step output</span>
                  <select
                    id={`${idPrefix}-from`}
                    disabled={disabled}
                    value={output.from}
                    onChange={(event) =>
                      applyDraft(
                        updateOutputSource(
                          draft,
                          index,
                          event.target.value,
                        ),
                      )
                    }
                  >
                    <option value="">Select a step output</option>
                    {options.map((option) => (
                      <option key={option.value} value={option.value}>
                        {option.label}
                      </option>
                    ))}
                    {output.from && !fromOption && (
                      <option value={output.from}>
                        {output.from} (unavailable)
                      </option>
                    )}
                  </select>
                </label>
                <label className="field" htmlFor={`${idPrefix}-model`}>
                  <span>Output model</span>
                  <select
                    id={`${idPrefix}-model`}
                    disabled={disabled || Boolean(output.from)}
                    value={output.model}
                    onChange={(event) =>
                      applyDraft(
                        updateOutputModel(
                          draft,
                          index,
                          event.target.value,
                        ),
                      )
                    }
                  >
                    <option value="">Select a model</option>
                    {draft.models.map((model) => (
                      <option key={model.path} value={model.path}>
                        {model.id} — {model.kind} ({model.path})
                      </option>
                    ))}
                    {output.model &&
                      !draft.models.some(
                        (model) => model.path === output.model,
                      ) && (
                        <option value={output.model}>
                          {output.model} (missing)
                        </option>
                      )}
                  </select>
                  <span className="muted small">
                    {output.from
                      ? 'The selected step output sets the model.'
                      : 'Select a step output to set the model.'}
                  </span>
                </label>
              </div>
              <div className="actions">
                <button
                  type="button"
                  className="danger"
                  disabled={disabled}
                  onClick={() => applyDraft(removeOutput(draft, index))}
                >
                  Remove output {output.name}
                </button>
              </div>
            </div>
          );
        })}
      </div>
    </section>
  );
}
