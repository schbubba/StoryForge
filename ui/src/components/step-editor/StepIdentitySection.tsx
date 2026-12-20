import {
  stepTypeKey,
  type WorkflowStep,
  type WorkflowStepType,
} from '../../lib/workflowBuilder';

interface StepIdentitySectionProps {
  step: WorkflowStep;
  prefix: string;
  type: WorkflowStepType | undefined;
  allStepTypes: readonly WorkflowStepType[];
  disabled: boolean;
  onChangeStepId: (value: string) => void;
  onChangeType: (key: string) => void;
  onUpdateStep: (patch: Partial<WorkflowStep>) => void;
}

export function StepIdentitySection({
  step,
  prefix,
  type,
  allStepTypes,
  disabled,
  onChangeStepId,
  onChangeType,
  onUpdateStep,
}: StepIdentitySectionProps) {
  return (
    <>
      <div className="builder-grid">
        <label className="field" htmlFor={`${prefix}-id`}>
          <span>Step id</span>
          <input
            id={`${prefix}-id`}
            disabled={disabled}
            value={step.id}
            onChange={(event) => onChangeStepId(event.target.value)}
          />
          <span className="muted small">
            Unique slug. Inputs, conditions and outputs refer to steps by this
            id.
          </span>
        </label>
        <label className="field" htmlFor={`${prefix}-type`}>
          <span>Step type</span>
          <select
            id={`${prefix}-type`}
            disabled={disabled}
            value={stepTypeKey(step)}
            onChange={(event) => onChangeType(event.target.value)}
          >
            {allStepTypes.map((candidate) => (
              <option
                key={stepTypeKey(candidate)}
                value={stepTypeKey(candidate)}
              >
                {candidate.id}@{candidate.version} — {candidate.purpose}
              </option>
            ))}
            {!type && (
              <option value={stepTypeKey(step)}>
                {step.type}@{step.version} (unknown step type)
              </option>
            )}
          </select>
        </label>
        <label className="field" htmlFor={`${prefix}-description`}>
          <span>Step description</span>
          <textarea
            id={`${prefix}-description`}
            rows={2}
            disabled={disabled}
            value={step.description}
            onChange={(event) =>
              onUpdateStep({ description: event.target.value })
            }
          />
        </label>
      </div>

      {type && (
        <div className="builder-help">
          <p>
            <strong>{type.purpose}.</strong> {type.description}
          </p>
          <p className="muted small">
            Runtime: {type.execution.runtime}. Capabilities:{' '}
            {type.execution.capabilities.join(', ') || 'none'}.
          </p>
          {type.validation.length > 0 && (
            <ul className="builder-help-list">
              {type.validation.map((requirement) => (
                <li key={requirement.id}>{requirement.description}</li>
              ))}
            </ul>
          )}
          {type.serviceKindPrefix && (
            <label className="field" htmlFor={`${prefix}-service-kind`}>
              <span>Connection binding (optional)</span>
              <input
                id={`${prefix}-service-kind`}
                disabled={disabled}
                placeholder={`${type.serviceKindPrefix}:<integration-id>`}
                value={step.serviceKind ?? ''}
                onChange={(event) => {
                  const value = event.target.value;
                  onUpdateStep({
                    serviceKind: value.trim() ? value : null,
                    operation: value.trim() ? type.operation ?? null : null,
                  });
                }}
              />
              <span className="muted small">
                Leave blank to use host provider settings. When set, operation
                is {type.operation ?? 'fixed by the contract'}. Credentials are
                stored in Connections, never in this workflow.
              </span>
            </label>
          )}
          {!type.serviceKindPrefix &&
            (step.serviceKind || step.operation) && (
              <div className="notice notice-warning">
                <p>
                  This step type does not accept a connection binding, but the
                  step sets {step.serviceKind ? 'serviceKind' : 'operation'}.
                </p>
                <div>
                  <button
                    type="button"
                    disabled={disabled}
                    onClick={() =>
                      onUpdateStep({ serviceKind: null, operation: null })
                    }
                  >
                    Clear binding
                  </button>
                </div>
              </div>
            )}
        </div>
      )}
    </>
  );
}
