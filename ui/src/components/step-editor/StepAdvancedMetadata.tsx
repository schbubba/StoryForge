import type { WorkflowStep } from '../../lib/workflowBuilder';
import { KeyValueEditor } from '../WorkflowBuilderControls';

interface StepAdvancedMetadataProps {
  step: WorkflowStep;
  stepIndex: number;
  disabled: boolean;
  onUpdateStep: (patch: Partial<WorkflowStep>) => void;
}

export function StepAdvancedMetadata({
  step,
  stepIndex,
  disabled,
  onUpdateStep,
}: StepAdvancedMetadataProps) {
  return (
    <details className="builder-advanced">
      <summary>Advanced step metadata</summary>
      <KeyValueEditor
        label={`Step ${step.id || stepIndex + 1} metadata`}
        entries={step.metadata ?? {}}
        disabled={disabled}
        addLabel="Add step metadata entry"
        onChange={(entries) => onUpdateStep({ metadata: entries })}
      />
    </details>
  );
}
