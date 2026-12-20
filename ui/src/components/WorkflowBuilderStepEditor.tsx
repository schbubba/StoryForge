import type {
  BuilderDraft,
  BuilderDiagnostic,
} from '../api/workflowBuilderApi';
import {
  diagnosticsForStep,
  executionOrder,
  findStepType,
  type WorkflowContracts,
  type WorkflowPort,
  type WorkflowStep,
} from '../lib/workflowBuilder';
import { BuilderDiagnostics } from './WorkflowBuilderControls';
import { StepAdvancedMetadata } from './step-editor/StepAdvancedMetadata';
import { StepConfigurationSection } from './step-editor/StepConfigurationSection';
import { StepDependenciesSection } from './step-editor/StepDependenciesSection';
import { StepHeader } from './step-editor/StepHeader';
import { StepIdentitySection } from './step-editor/StepIdentitySection';
import { StepInputsSection } from './step-editor/StepInputsSection';
import { StepOutputsSection } from './step-editor/StepOutputsSection';
import {
  changeStepIdInDraft,
  conditionPathOptions,
  updateConfigurationInDraft,
  updateStepInDraft,
} from './step-editor/stepEditorHelpers';
import {
  addInputPortInDraft,
  changeInputPortInDraft,
  changeInputSourceInDraft,
  removeInputInDraft,
  updateInputInDraft,
  type StepInputPatch,
} from './step-editor/stepInputUpdates';
import {
  addOutputPortInDraft,
  changeOutputPortInDraft,
  removeOutputInDraft,
  updateOutputInDraft,
  type StepOutputPatch,
} from './step-editor/stepOutputUpdates';
import { applyStepTypeChange } from './step-editor/stepTypeChange';
import { useStepCondition } from './step-editor/useStepCondition';

interface WorkflowBuilderStepEditorProps {
  draft: BuilderDraft;
  stepIndex: number;
  contracts: WorkflowContracts | null;
  diagnostics: readonly BuilderDiagnostic[];
  disabled?: boolean;
  onChange: (draft: BuilderDraft) => void;
  onMoveUp: () => void;
  onMoveDown: () => void;
  onRemove: () => void;
}

export function WorkflowBuilderStepEditor({
  draft,
  stepIndex,
  contracts,
  diagnostics,
  disabled = false,
  onChange,
  onMoveUp,
  onMoveDown,
  onRemove,
}: WorkflowBuilderStepEditorProps) {
  const step = draft.steps[stepIndex];
  const type = findStepType(contracts, step.type, step.version);
  const prefix = `builder-step-${stepIndex}`;
  const stepDiagnostics = diagnosticsForStep(diagnostics, step.id);
  const inputs = type?.inputs ?? [];
  const outputs = type?.outputs ?? [];
  const allStepTypes = contracts?.stepTypes ?? [];
  const executions = executionOrder(draft.steps);
  const position =
    executions.items.find((item) => item.step === step)?.position ?? null;
  const conditionPaths = conditionPathOptions(draft, step.id);
  const { conditionPath, conditionOperator, conditionValue, setCondition } =
    useStepCondition({ draft, step, stepIndex, onChange });

  const updateStep = (patch: Partial<WorkflowStep>) => {
    onChange(updateStepInDraft(draft, stepIndex, patch));
  };

  const changeStepId = (value: string) => {
    onChange(changeStepIdInDraft(draft, stepIndex, value));
  };

  const changeType = (key: string) => {
    const separator = key.lastIndexOf('@');
    if (separator <= 0) {
      return;
    }
    const typeId = key.slice(0, separator);
    const version = key.slice(separator + 1);
    const nextType = findStepType(contracts, typeId, version);
    if (!nextType) {
      return;
    }
    onChange(applyStepTypeChange(draft, stepIndex, contracts, nextType));
  };

  const updateConfig = (name: string, value: string) => {
    onChange(updateConfigurationInDraft(draft, stepIndex, name, value));
  };

  const updateInput = (inputIndex: number, patch: StepInputPatch) => {
    onChange(updateInputInDraft(draft, stepIndex, inputIndex, patch));
  };

  const changeInputPort = (inputIndex: number, name: string) => {
    onChange(
      changeInputPortInDraft(draft, stepIndex, inputs, inputIndex, name),
    );
  };

  const changeInputSource = (inputIndex: number, value: string) => {
    onChange(
      changeInputSourceInDraft(draft, stepIndex, inputs, inputIndex, value),
    );
  };

  const changeOutputPort = (outputIndex: number, name: string) => {
    onChange(
      changeOutputPortInDraft(draft, stepIndex, outputs, outputIndex, name),
    );
  };

  const updateOutput = (outputIndex: number, patch: StepOutputPatch) => {
    onChange(updateOutputInDraft(draft, stepIndex, outputIndex, patch));
  };

  const addInputPort = (port: WorkflowPort) => {
    onChange(addInputPortInDraft(draft, stepIndex, port));
  };

  const addOutputPort = (port: WorkflowPort) => {
    onChange(addOutputPortInDraft(draft, stepIndex, port));
  };

  const removeInput = (inputIndex: number) => {
    onChange(removeInputInDraft(draft, stepIndex, inputIndex));
  };

  const removeOutput = (outputIndex: number) => {
    onChange(removeOutputInDraft(draft, stepIndex, outputIndex));
  };

  const changeDependsOn = (dependsOn: string[]) => {
    updateStep({ dependsOn });
  };

  return (
    <article
      className="builder-card builder-step"
      aria-label={`Step ${step.id || stepIndex + 1}`}
    >
      <StepHeader
        step={step}
        stepIndex={stepIndex}
        stepCount={draft.steps.length}
        position={position}
        disabled={disabled}
        onMoveUp={onMoveUp}
        onMoveDown={onMoveDown}
        onRemove={onRemove}
      />
      <BuilderDiagnostics diagnostics={stepDiagnostics} />

      <StepIdentitySection
        step={step}
        prefix={prefix}
        type={type}
        allStepTypes={allStepTypes}
        disabled={disabled}
        onChangeStepId={changeStepId}
        onChangeType={changeType}
        onUpdateStep={updateStep}
      />

      {type && (
        <StepConfigurationSection
          draft={draft}
          step={step}
          stepIndex={stepIndex}
          type={type}
          prefix={prefix}
          disabled={disabled}
          onUpdateConfig={updateConfig}
        />
      )}

      {type && (
        <StepInputsSection
          draft={draft}
          step={step}
          ports={inputs}
          prefix={prefix}
          disabled={disabled}
          onUpdateInput={updateInput}
          onChangeInputPort={changeInputPort}
          onChangeInputSource={changeInputSource}
          onAddInputPort={addInputPort}
          onRemoveInput={removeInput}
        />
      )}

      {type && (
        <StepOutputsSection
          draft={draft}
          step={step}
          ports={outputs}
          prefix={prefix}
          disabled={disabled}
          onUpdateOutput={updateOutput}
          onChangeOutputPort={changeOutputPort}
          onAddOutputPort={addOutputPort}
          onRemoveOutput={removeOutput}
        />
      )}

      <StepDependenciesSection
        draft={draft}
        step={step}
        prefix={prefix}
        disabled={disabled}
        conditionPath={conditionPath}
        conditionOperator={conditionOperator}
        conditionValue={conditionValue}
        conditionPaths={conditionPaths}
        onChangeCondition={setCondition}
        onChangeDependsOn={changeDependsOn}
      />

      <StepAdvancedMetadata
        step={step}
        stepIndex={stepIndex}
        disabled={disabled}
        onUpdateStep={updateStep}
      />
    </article>
  );
}
