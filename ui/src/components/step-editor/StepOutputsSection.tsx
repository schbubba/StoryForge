import type { BuilderDraft } from '../../api/workflowBuilderApi';
import type {
  WorkflowPort,
  WorkflowStep,
} from '../../lib/workflowBuilder';
import {
  missingPorts,
  modelOptionsForKind,
  portFor,
} from './stepEditorHelpers';
import type { StepOutputPatch } from './stepOutputUpdates';

interface StepOutputsSectionProps {
  draft: BuilderDraft;
  step: WorkflowStep;
  ports: readonly WorkflowPort[];
  prefix: string;
  disabled: boolean;
  onUpdateOutput: (outputIndex: number, patch: StepOutputPatch) => void;
  onChangeOutputPort: (outputIndex: number, name: string) => void;
  onAddOutputPort: (port: WorkflowPort) => void;
  onRemoveOutput: (outputIndex: number) => void;
}

export function StepOutputsSection({
  draft,
  step,
  ports,
  prefix,
  disabled,
  onUpdateOutput,
  onChangeOutputPort,
  onAddOutputPort,
  onRemoveOutput,
}: StepOutputsSectionProps) {
  const missingRequiredOutputs = missingPorts(ports, step.outputs, true);
  const missingOptionalOutputs = missingPorts(ports, step.outputs, false);

  return (
    <section className="builder-subsection" aria-label="Step outputs">
      <h5>Outputs</h5>
      {ports.length === 0 && step.outputs.length === 0 && (
        <p className="muted small">This step type has no outputs.</p>
      )}
      {step.outputs.map((output, outputIndex) => {
        const port = portFor(ports, output.name);
        const portKind = port?.kind ?? null;
        const modelPaths = modelOptionsForKind(draft, portKind);
        const currentModel = output.model;
        const modelExists =
          !currentModel || modelPaths.includes(currentModel);
        const outputId = `${prefix}-output-${outputIndex}`;
        const requiredPort = Boolean(port?.required);
        return (
          <div className="builder-connection" key={outputIndex}>
            <div className="builder-grid">
              <label className="field" htmlFor={`${outputId}-port`}>
                <span>
                  Output port{' '}
                  {requiredPort && <span className="badge">required</span>}
                </span>
                <select
                  id={`${outputId}-port`}
                  disabled={disabled}
                  value={output.name}
                  onChange={(event) =>
                    onChangeOutputPort(outputIndex, event.target.value)
                  }
                >
                  {ports
                    .filter(
                      (candidate) =>
                        candidate.name === output.name ||
                        !step.outputs.some(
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
                    <option value={output.name}>
                      {output.name} (not in contract)
                    </option>
                  )}
                </select>
                {port && (
                  <span className="muted small">{port.description}</span>
                )}
              </label>
              <label className="field" htmlFor={`${outputId}-model`}>
                <span>Output model</span>
                <select
                  id={`${outputId}-model`}
                  disabled={disabled}
                  value={currentModel}
                  onChange={(event) =>
                    onUpdateOutput(outputIndex, {
                      model: event.target.value,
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
                  {!modelExists && currentModel && (
                    <option value={currentModel}>
                      {currentModel} (wrong kind or missing)
                    </option>
                  )}
                </select>
                <span className="muted small">
                  {portKind
                    ? `Models of kind ${portKind} are listed.`
                    : 'Package model file that describes this output.'}
                </span>
              </label>
            </div>
            {!requiredPort && (
              <div className="actions">
                <button
                  type="button"
                  className="danger"
                  disabled={disabled}
                  onClick={() => onRemoveOutput(outputIndex)}
                >
                  Remove output {output.name}
                </button>
              </div>
            )}
          </div>
        );
      })}
      {missingRequiredOutputs.length > 0 && (
        <div className="notice notice-warning">
          <p>
            Required output ports are missing:
            {missingRequiredOutputs.map((port) => port.name).join(', ')}.
          </p>
          <div className="actions">
            {missingRequiredOutputs.map((port) => (
              <button
                key={port.name}
                type="button"
                disabled={disabled}
                onClick={() => onAddOutputPort(port)}
              >
                Add required output {port.name}
              </button>
            ))}
          </div>
        </div>
      )}
      {missingOptionalOutputs.length > 0 && (
        <div className="actions">
          {missingOptionalOutputs.map((port) => (
            <button
              key={port.name}
              type="button"
              disabled={disabled}
              onClick={() => onAddOutputPort(port)}
            >
              Add optional output {port.name}
            </button>
          ))}
        </div>
      )}
    </section>
  );
}
