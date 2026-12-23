import type { WorkflowStep } from '../../lib/workflowBuilder';

interface StepHeaderProps {
  step: WorkflowStep;
  stepIndex: number;
  stepCount: number;
  position: number | null;
  disabled: boolean;
  onMoveUp: () => void;
  onMoveDown: () => void;
  onRemove: () => void;
}

export function StepHeader({
  step,
  stepIndex,
  stepCount,
  position,
  disabled,
  onMoveUp,
  onMoveDown,
  onRemove,
}: StepHeaderProps) {
  return (
    <div className="builder-card-head">
      <div>
        <h4>
          Step {stepIndex + 1}: {step.id || '(no id)'}
        </h4>
        <p className="muted small">
          {step.type}@{step.version}
          {position
            ? ` · runs at position ${position}`
            : ' · part of a dependency cycle'}
          {step.when ? ' · conditional' : ''}
        </p>
      </div>
      <div className="actions">
        <button
          type="button"
          disabled={disabled || stepIndex === 0}
          onClick={onMoveUp}
          aria-label={`Move up step ${step.id || stepIndex + 1}`}
        >
          Move up
        </button>
        <button
          type="button"
          disabled={disabled || stepIndex === stepCount - 1}
          onClick={onMoveDown}
          aria-label={`Move down step ${step.id || stepIndex + 1}`}
        >
          Move down
        </button>
        <button
          type="button"
          className="danger"
          disabled={disabled}
          onClick={onRemove}
          aria-label={`Remove step ${step.id || stepIndex + 1}`}
        >
          Remove step
        </button>
      </div>
    </div>
  );
}
