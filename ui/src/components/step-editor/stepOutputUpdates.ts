import type { BuilderDraft } from '../../api/workflowBuilderApi';
import {
  kindForModelPath,
  modelForKind,
  type WorkflowPort,
  type WorkflowStep,
} from '../../lib/workflowBuilder';
import { portFor, updateStepInDraft } from './stepEditorHelpers';

export type StepOutputPatch = Partial<WorkflowStep['outputs'][number]>;

export function updateOutputInDraft(
  draft: BuilderDraft,
  stepIndex: number,
  outputIndex: number,
  patch: StepOutputPatch,
): BuilderDraft {
  const step = draft.steps[stepIndex];
  return updateStepInDraft(draft, stepIndex, {
    outputs: step.outputs.map((output, index) =>
      index === outputIndex ? { ...output, ...patch } : output,
    ),
  });
}

export function changeOutputPortInDraft(
  draft: BuilderDraft,
  stepIndex: number,
  ports: readonly WorkflowPort[],
  outputIndex: number,
  name: string,
): BuilderDraft {
  const step = draft.steps[stepIndex];
  const output = step.outputs[outputIndex];
  const nextPort = portFor(ports, name);
  const modelKind = kindForModelPath(draft.models, output.model);
  const keepModel = !nextPort || modelKind === nextPort.kind;
  return updateStepInDraft(draft, stepIndex, {
    outputs: step.outputs.map((item, index) =>
      index === outputIndex
        ? {
            ...item,
            name,
            model: keepModel
              ? item.model
              : modelForKind(draft.models, nextPort!.kind),
          }
        : item,
    ),
  });
}

export function addOutputPortInDraft(
  draft: BuilderDraft,
  stepIndex: number,
  port: WorkflowPort,
): BuilderDraft {
  const step = draft.steps[stepIndex];
  return updateStepInDraft(draft, stepIndex, {
    outputs: [
      ...step.outputs,
      {
        name: port.name,
        model: modelForKind(draft.models, port.kind),
      },
    ],
  });
}

export function removeOutputInDraft(
  draft: BuilderDraft,
  stepIndex: number,
  outputIndex: number,
): BuilderDraft {
  const step = draft.steps[stepIndex];
  return updateStepInDraft(draft, stepIndex, {
    outputs: step.outputs.filter((_, index) => index !== outputIndex),
  });
}
