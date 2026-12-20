import type { BuilderDraft } from '../../api/workflowBuilderApi';
import {
  connectionOptions,
  kindForModelPath,
  modelForKind,
  wouldCreateDependencyCycle,
  type WorkflowPort,
  type WorkflowStep,
} from '../../lib/workflowBuilder';
import { portFor, updateStepInDraft } from './stepEditorHelpers';

export type StepInputPatch = Partial<WorkflowStep['inputs'][number]>;

export function updateInputInDraft(
  draft: BuilderDraft,
  stepIndex: number,
  inputIndex: number,
  patch: StepInputPatch,
): BuilderDraft {
  const step = draft.steps[stepIndex];
  return updateStepInDraft(draft, stepIndex, {
    inputs: step.inputs.map((input, index) =>
      index === inputIndex ? { ...input, ...patch } : input,
    ),
  });
}

export function changeInputPortInDraft(
  draft: BuilderDraft,
  stepIndex: number,
  ports: readonly WorkflowPort[],
  inputIndex: number,
  name: string,
): BuilderDraft {
  const step = draft.steps[stepIndex];
  const input = step.inputs[inputIndex];
  const nextPort = portFor(ports, name);
  const sourceKind =
    input.from && !input.from.startsWith('inputs.')
      ? (() => {
          const sourceStepId = input.from!.split('.')[0];
          const sourceOutputName = input.from!.split('.')[1];
          const sourceStep = draft.steps.find(
            (item) => item.id === sourceStepId,
          );
          const sourceOutput = sourceStep?.outputs.find(
            (item) => item.name === sourceOutputName,
          );
          return kindForModelPath(draft.models, sourceOutput?.model);
        })()
      : null;
  const modelKind = kindForModelPath(draft.models, input.model);
  const keepConnection =
    !nextPort || !input.from || sourceKind === nextPort.kind;
  const keepModel = !nextPort || modelKind === nextPort.kind;
  return updateInputInDraft(draft, stepIndex, inputIndex, {
    name,
    model: keepModel
      ? input.model
      : modelForKind(draft.models, nextPort!.kind),
    from: keepConnection ? input.from : null,
  });
}

export function changeInputSourceInDraft(
  draft: BuilderDraft,
  stepIndex: number,
  ports: readonly WorkflowPort[],
  inputIndex: number,
  value: string,
): BuilderDraft {
  const step = draft.steps[stepIndex];
  const input = step.inputs[inputIndex];
  const port = portFor(ports, input.name);
  if (!value) {
    return updateInputInDraft(draft, stepIndex, inputIndex, { from: null });
  }
  const options = connectionOptions(
    draft,
    step.id,
    port?.kind ?? 'text',
  );
  const fromInput = options.inputs.find((option) => option.value === value);
  const fromStep = options.stepOutputs.find(
    (option) => option.value === value,
  );
  const connection = fromInput ?? fromStep;
  if (!connection) {
    return updateInputInDraft(draft, stepIndex, inputIndex, { from: value });
  }
  let nextDependencies = [...step.dependsOn];
  if (fromStep) {
    const sourceStepId = value.split('.')[0];
    if (
      sourceStepId &&
      sourceStepId !== step.id &&
      !nextDependencies.includes(sourceStepId) &&
      !wouldCreateDependencyCycle(draft.steps, step.id, sourceStepId)
    ) {
      nextDependencies = [...nextDependencies, sourceStepId];
    }
  }
  return updateStepInDraft(draft, stepIndex, {
    dependsOn: nextDependencies,
    inputs: step.inputs.map((item, index) =>
      index === inputIndex
        ? { ...item, from: value, model: connection.model }
        : item,
    ),
  });
}

export function addInputPortInDraft(
  draft: BuilderDraft,
  stepIndex: number,
  port: WorkflowPort,
): BuilderDraft {
  const step = draft.steps[stepIndex];
  return updateStepInDraft(draft, stepIndex, {
    inputs: [
      ...step.inputs,
      {
        name: port.name,
        model: modelForKind(draft.models, port.kind),
        from: null,
      },
    ],
  });
}

export function removeInputInDraft(
  draft: BuilderDraft,
  stepIndex: number,
  inputIndex: number,
): BuilderDraft {
  const step = draft.steps[stepIndex];
  return updateStepInDraft(draft, stepIndex, {
    inputs: step.inputs.filter((_, index) => index !== inputIndex),
  });
}
