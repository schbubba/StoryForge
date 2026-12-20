import type { BuilderDraft } from '../../api/workflowBuilderApi';
import {
  capabilityDeclarations,
  findModel,
  modelForKind,
  withCapabilities,
  type WorkflowContracts,
  type WorkflowStepType,
} from '../../lib/workflowBuilder';

/** Apply a step type change and reconcile inputs, outputs and capabilities. */
export function applyStepTypeChange(
  draft: BuilderDraft,
  stepIndex: number,
  contracts: WorkflowContracts | null,
  nextType: WorkflowStepType,
): BuilderDraft {
  const step = draft.steps[stepIndex];

  const nextInputs = nextType.inputs
    .filter(
      (port) =>
        port.required ||
        step.inputs.some((input) => input.name === port.name),
    )
    .map((port) => {
      const existing = step.inputs.find((input) => input.name === port.name);
      if (existing) {
        const model = findModel(draft.models, existing.model);
        return model && model.kind === port.kind
          ? existing
          : {
              ...existing,
              model: modelForKind(draft.models, port.kind),
            };
      }
      return {
        name: port.name,
        model: modelForKind(draft.models, port.kind),
        from: null,
      };
    });

  const nextOutputs = nextType.outputs
    .filter(
      (port) =>
        port.required ||
        step.outputs.some((output) => output.name === port.name),
    )
    .map((port) => {
      const existing = step.outputs.find(
        (output) => output.name === port.name,
      );
      if (existing) {
        const model = findModel(draft.models, existing.model);
        return model && model.kind === port.kind
          ? existing
          : { ...existing, model: modelForKind(draft.models, port.kind) };
      }
      return {
        name: port.name,
        model: modelForKind(draft.models, port.kind),
      };
    });

  const hasService = Boolean(nextType.serviceKindPrefix);
  const nextServiceKind = hasService ? step.serviceKind ?? null : null;
  const nextOperation =
    hasService && nextServiceKind?.trim()
      ? nextType.operation ?? null
      : hasService
        ? step.operation && step.serviceKind ? nextType.operation ?? null : null
        : null;

  return {
    ...draft,
    requiredCapabilities: withCapabilities(
      draft.requiredCapabilities,
      capabilityDeclarations(nextType, contracts),
    ),
    steps: draft.steps.map((item, index) =>
      index === stepIndex
        ? {
            ...item,
            type: nextType.id,
            version: nextType.version,
            description: item.description || nextType.purpose,
            inputs: nextInputs,
            outputs: nextOutputs,
            serviceKind: nextServiceKind,
            operation: nextServiceKind ? nextOperation : null,
          }
        : item,
    ),
  };
}
