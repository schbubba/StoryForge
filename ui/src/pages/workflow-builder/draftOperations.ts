import type {
  BuilderDraft,
  BuilderDraftSummary,
} from '../../api/workflowBuilderApi';
import {
  capabilityDeclarations,
  modelForKind,
  modelPathForId,
  uniqueId,
  withCapabilities,
  type WorkflowContracts,
  type WorkflowModel,
  type WorkflowStep,
} from '../../lib/workflowBuilder';

export function summaryOf(draft: BuilderDraft): BuilderDraftSummary {
  return {
    draftId: draft.draftId,
    id: draft.id,
    name: draft.name,
    version: draft.version,
    description: draft.description,
    createdAt: draft.createdAt,
    updatedAt: draft.updatedAt,
    publishedVersions: draft.publishedVersions,
  };
}

export function addModel(draft: BuilderDraft): BuilderDraft {
  const id = uniqueId(
    'model',
    draft.models.map((model) => model.id),
  );
  const path = modelPathForId(id);
  const model: WorkflowModel = {
    id,
    name: 'New model',
    version: '1.0.0',
    kind: 'object',
    description: 'Describe this data model.',
    path,
    fields: [
      {
        name: 'value',
        type: 'string',
        required: true,
        description: '',
        model: null,
        items: null,
        constraints: {},
      },
    ],
  };
  return { ...draft, models: [...draft.models, model] };
}

export function addStep(
  draft: BuilderDraft,
  contracts: WorkflowContracts | null,
): BuilderDraft | null {
  if (!contracts || contracts.stepTypes.length === 0) {
    return null;
  }
  const type =
    contracts.stepTypes.find((candidate) => candidate.id === 'text.generate') ??
    contracts.stepTypes[0];
  const id = uniqueId(
    'step',
    draft.steps.map((step) => step.id),
  );
  const step: WorkflowStep = {
    id,
    type: type.id,
    version: type.version,
    description: type.purpose,
    metadata: {},
    configuration: {},
    inputs: type.inputs
      .filter((port) => port.required)
      .map((port) => ({
        name: port.name,
        model: modelForKind(draft.models, port.kind),
        from: null,
      })),
    outputs: type.outputs
      .filter((port) => port.required)
      .map((port) => ({
        name: port.name,
        model: modelForKind(draft.models, port.kind),
      })),
    dependsOn: draft.steps.length > 0 ? [draft.steps[draft.steps.length - 1].id] : [],
    when: null,
    serviceKind: null,
    operation: null,
  };
  return {
    ...draft,
    requiredCapabilities: withCapabilities(
      draft.requiredCapabilities,
      capabilityDeclarations(type, contracts),
    ),
    steps: [...draft.steps, step],
  };
}

export function removeStep(draft: BuilderDraft, stepIndex: number): BuilderDraft {
  const removed = draft.steps[stepIndex];
  const removedId = removed.id;
  if (!removedId) {
    return {
      ...draft,
      steps: draft.steps.filter((_, index) => index !== stepIndex),
    };
  }
  return {
    ...draft,
    outputs: draft.outputs.filter(
      (output) =>
        output.from !== removedId && !output.from.startsWith(`${removedId}.`),
    ),
    steps: draft.steps
      .filter((_, index) => index !== stepIndex)
      .map((step) => ({
        ...step,
        dependsOn: step.dependsOn.filter(
          (dependency) => dependency !== removedId,
        ),
        inputs: step.inputs.map((input) =>
          input.from &&
          (input.from === removedId || input.from.startsWith(`${removedId}.`))
            ? { ...input, from: null }
            : input,
        ),
        when:
          step.when &&
          (step.when === removedId || step.when.startsWith(`${removedId}.`))
            ? null
            : step.when,
      })),
  };
}

export function moveItem<T>(items: readonly T[], from: number, to: number): T[] {
  if (to < 0 || to >= items.length) {
    return [...items];
  }
  const next = [...items];
  const [item] = next.splice(from, 1);
  next.splice(to, 0, item);
  return next;
}

export function addInput(draft: BuilderDraft): BuilderDraft {
  const name = uniqueId(
    'input',
    draft.inputs.map((input) => input.name),
  );
  return {
    ...draft,
    inputs: [
      ...draft.inputs,
      {
        name,
        model: draft.models[0]?.path ?? '',
        required: true,
        description: '',
      },
    ],
  };
}

export function renameInput(
  draft: BuilderDraft,
  index: number,
  newName: string,
): BuilderDraft {
  const oldName = draft.inputs[index]?.name ?? '';
  return {
    ...draft,
    inputs: draft.inputs.map((item, itemIndex) =>
      itemIndex === index ? { ...item, name: newName } : item,
    ),
    steps:
      oldName && newName !== oldName
        ? draft.steps.map((step) => ({
            ...step,
            inputs: step.inputs.map((stepInput) =>
              stepInput.from === `inputs.${oldName}`
                ? { ...stepInput, from: `inputs.${newName}` }
                : stepInput,
            ),
          }))
        : draft.steps,
  };
}

export function changeInputModel(
  draft: BuilderDraft,
  index: number,
  modelPath: string,
): BuilderDraft {
  const inputName = draft.inputs[index]?.name ?? '';
  return {
    ...draft,
    inputs: draft.inputs.map((item, itemIndex) =>
      itemIndex === index ? { ...item, model: modelPath } : item,
    ),
    steps: draft.steps.map((step) => ({
      ...step,
      inputs: step.inputs.map((stepInput) =>
        stepInput.from === `inputs.${inputName}`
          ? { ...stepInput, model: modelPath }
          : stepInput,
      ),
    })),
  };
}

export function updateInput(
  draft: BuilderDraft,
  index: number,
  patch: { required?: boolean; description?: string },
): BuilderDraft {
  return {
    ...draft,
    inputs: draft.inputs.map((item, itemIndex) =>
      itemIndex === index ? { ...item, ...patch } : item,
    ),
  };
}

export function removeInput(draft: BuilderDraft, index: number): BuilderDraft {
  const removedName = draft.inputs[index]?.name ?? '';
  return {
    ...draft,
    inputs: draft.inputs.filter((_, itemIndex) => itemIndex !== index),
    steps: removedName
      ? draft.steps.map((step) => ({
          ...step,
          inputs: step.inputs.map((stepInput) =>
            stepInput.from === `inputs.${removedName}`
              ? { ...stepInput, from: null }
              : stepInput,
          ),
        }))
      : draft.steps,
  };
}

export function addOutput(draft: BuilderDraft): BuilderDraft {
  const name = uniqueId(
    'output',
    draft.outputs.map((output) => output.name),
  );
  const firstOutput = draft.steps.find(
    (step) => step.outputs.length > 0,
  )?.outputs[0];
  return {
    ...draft,
    schema:
      draft.schema === 'storyforge.workflow/v1'
        ? 'storyforge.workflow/v2'
        : draft.schema,
    outputs: [
      ...draft.outputs,
      {
        name,
        model: firstOutput?.model ?? '',
        from: firstOutput
          ? `${draft.steps.find((step) => step.outputs.includes(firstOutput))?.id}.${firstOutput.name}`
          : '',
      },
    ],
  };
}

export function renameOutput(
  draft: BuilderDraft,
  index: number,
  name: string,
): BuilderDraft {
  return {
    ...draft,
    outputs: draft.outputs.map((item, itemIndex) =>
      itemIndex === index ? { ...item, name } : item,
    ),
  };
}

export function updateOutputSource(
  draft: BuilderDraft,
  index: number,
  from: string,
): BuilderDraft {
  const options = draft.steps.flatMap((step) =>
    step.outputs.map((stepOutput) => ({
      value: `${step.id}.${stepOutput.name}`,
      model: stepOutput.model,
    })),
  );
  const selected = options.find((option) => option.value === from);
  return {
    ...draft,
    outputs: draft.outputs.map((item, itemIndex) =>
      itemIndex === index
        ? {
            ...item,
            from,
            model: selected?.model ?? item.model,
          }
        : item,
    ),
  };
}

export function updateOutputModel(
  draft: BuilderDraft,
  index: number,
  model: string,
): BuilderDraft {
  return {
    ...draft,
    outputs: draft.outputs.map((item, itemIndex) =>
      itemIndex === index ? { ...item, model } : item,
    ),
  };
}

export function removeOutput(draft: BuilderDraft, index: number): BuilderDraft {
  return {
    ...draft,
    outputs: draft.outputs.filter((_, itemIndex) => itemIndex !== index),
  };
}
