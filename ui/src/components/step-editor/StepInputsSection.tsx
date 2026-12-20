import type { BuilderDraft } from '../../api/workflowBuilderApi';
import {
  connectionOptions,
  wouldCreateDependencyCycle,
  type WorkflowPort,
  type WorkflowStep,
} from '../../lib/workflowBuilder';
import {
  missingPorts,
  modelOptionsForKind,
  portFor,
} from './stepEditorHelpers';
import type { StepInputPatch } from './stepInputUpdates';

interface StepInputsSectionProps {
  draft: BuilderDraft;
  step: WorkflowStep;
  ports: readonly WorkflowPort[];
  prefix: string;
  disabled: boolean;
  onUpdateInput: (inputIndex: number, patch: StepInputPatch) => void;
  onChangeInputPort: (inputIndex: number, name: string) => void;
  onChangeInputSource: (inputIndex: number, value: string) => void;
  onAddInputPort: (port: WorkflowPort) => void;
  onRemoveInput: (inputIndex: number) => void;
}

export function StepInputsSection({
  draft,
  step,
  ports,
  prefix,
  disabled,
  onUpdateInput,
  onChangeInputPort,
  onChangeInputSource,
  onAddInputPort,
  onRemoveInput,
}: StepInputsSectionProps) {
  const missingRequiredInputs = missingPorts(ports, step.inputs, true);
  const missingOptionalInputs = missingPorts(ports, step.inputs, false);

  return (
    <section className="builder-subsection" aria-label="Step inputs">
      <h5>Inputs</h5>
      {ports.length === 0 && step.inputs.length === 0 && (
        <p className="muted small">This step type has no inputs.</p>
      )}
      {step.inputs.map((input, inputIndex) => {
        const port = portFor(ports, input.name);
        const portKind = port?.kind ?? null;
        const modelPaths = modelOptionsForKind(draft, portKind);
        const connection = connectionOptions(
          draft,
          step.id,
          portKind ?? 'text',
        );
        const validStepOutputs = connection.stepOutputs.filter((option) => {
          const sourceStepId = option.value.split('.')[0];
          return (
            sourceStepId === step.id ||
            !wouldCreateDependencyCycle(draft.steps, step.id, sourceStepId)
          );
        });
        const currentFrom = input.from ?? '';
        const fromExists =
          !currentFrom ||
          connection.inputs.some((option) => option.value === currentFrom) ||
          validStepOutputs.some((option) => option.value === currentFrom);
        const currentModel = input.model ?? '';
        const modelExists =
          !currentModel || modelPaths.includes(currentModel);
        const inputId = `${prefix}-input-${inputIndex}`;
        const requiredPort = Boolean(port?.required);
        return (
          <div className="builder-connection" key={inputIndex}>
            <div className="builder-grid">
              <label className="field" htmlFor={`${inputId}-port`}>
                <span>
                  Input port{' '}
                  {requiredPort && <span className="badge">required</span>}
                </span>
                <select
                  id={`${inputId}-port`}
                  disabled={disabled}
                  value={input.name}
                  onChange={(event) =>
                    onChangeInputPort(inputIndex, event.target.value)
                  }
                >
                  {ports
                    .filter(
                      (candidate) =>
                        candidate.name === input.name ||
                        !step.inputs.some(
                          (other) => other.name === candidate.name,
                        ),
                    )
                    .map((candidate) => (
                      <option key={candidate.name} value={candidate.name}>
                        {candidate.name} ({candidate.kind})
                        {candidate.required ? ' — required' : ''}
                      </option>
                    ))}
                  {!port && (
                    <option value={input.name}>
                      {input.name} (not in contract)
                    </option>
                  )}
                </select>
                {port && (
                  <span className="muted small">{port.description}</span>
                )}
              </label>
              <label className="field" htmlFor={`${inputId}-source`}>
                <span>Connect from</span>
                <select
                  id={`${inputId}-source`}
                  disabled={disabled}
                  value={currentFrom}
                  onChange={(event) =>
                    onChangeInputSource(inputIndex, event.target.value)
                  }
                >
                  <option value="">None — use the model below</option>
                  {connection.inputs.length > 0 && (
                    <optgroup label="Workflow inputs">
                      {connection.inputs.map((option) => (
                        <option key={option.value} value={option.value}>
                          {option.label} ({option.kind})
                        </option>
                      ))}
                    </optgroup>
                  )}
                  {validStepOutputs.length > 0 && (
                    <optgroup label="Step outputs">
                      {validStepOutputs.map((option) => (
                        <option key={option.value} value={option.value}>
                          {option.label} ({option.kind})
                        </option>
                      ))}
                    </optgroup>
                  )}
                  {!fromExists && (
                    <option value={currentFrom}>
                      {currentFrom} (unavailable)
                    </option>
                  )}
                </select>
                <span className="muted small">
                  Only compatible outputs are listed. Selecting a step output
                  also adds a dependency.
                </span>
              </label>
              <label className="field" htmlFor={`${inputId}-model`}>
                <span>Model</span>
                <select
                  id={`${inputId}-model`}
                  disabled={disabled || Boolean(currentFrom)}
                  value={currentModel}
                  onChange={(event) =>
                    onUpdateInput(inputIndex, {
                      model: event.target.value || null,
                    })
                  }
                >
                  <option value="">Select a model</option>
                  {modelPaths.map((path) => {
                    const model = draft.models.find(
                      (item) => item.path === path,
                    );
                    return (
                      <option key={path} value={path}>
                        {model?.id || path} — {model?.kind ?? 'model'}
                      </option>
                    );
                  })}
                  {!modelExists && (
                    <option value={currentModel}>
                      {currentModel} (wrong kind or missing)
                    </option>
                  )}
                </select>
                <span className="muted small">
                  {currentFrom
                    ? 'The connected source sets the model.'
                    : portKind
                      ? `Models of kind ${portKind} are listed.`
                      : 'Package model file used by this port.'}
                </span>
              </label>
            </div>
            {!requiredPort && (
              <div className="actions">
                <button
                  type="button"
                  className="danger"
                  disabled={disabled}
                  onClick={() => onRemoveInput(inputIndex)}
                >
                  Remove input {input.name}
                </button>
              </div>
            )}
          </div>
        );
      })}
      {missingRequiredInputs.length > 0 && (
        <div className="notice notice-warning">
          <p>
            Required input ports are missing:
            {missingRequiredInputs.map((port) => port.name).join(', ')}.
          </p>
          <div className="actions">
            {missingRequiredInputs.map((port) => (
              <button
                key={port.name}
                type="button"
                disabled={disabled}
                onClick={() => onAddInputPort(port)}
              >
                Add required input {port.name}
              </button>
            ))}
          </div>
        </div>
      )}
      {missingOptionalInputs.length > 0 && (
        <div className="actions">
          {missingOptionalInputs.map((port) => (
            <button
              key={port.name}
              type="button"
              disabled={disabled}
              onClick={() => onAddInputPort(port)}
            >
              Add optional input {port.name}
            </button>
          ))}
        </div>
      )}
    </section>
  );
}
