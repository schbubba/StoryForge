import type { BuilderDraft } from '../../api/workflowBuilderApi';
import {
  conditionSourceStep,
  findModel,
  wouldCreateDependencyCycle,
  type WorkflowPort,
  type WorkflowStep,
} from '../../lib/workflowBuilder';

export interface ParsedCondition {
  path: string;
  operator: string;
  value: string;
}

export function parseCondition(when: string | null | undefined): ParsedCondition {
  if (!when?.trim()) {
    return { path: '', operator: '>=', value: '' };
  }
  const match = /^(.*?)\s*(<=|>=|==|!=|<|>|contains)\s*(.+)$/.exec(
    when.trim(),
  );
  if (!match) {
    return { path: when.trim(), operator: '>=', value: '' };
  }
  return { path: match[1].trim(), operator: match[2], value: match[3].trim() };
}

export function conditionPathOptions(
  draft: BuilderDraft,
  currentStepId: string,
): string[] {
  const paths = new Set<string>();
  for (const step of draft.steps) {
    if (step.id === currentStepId) {
      continue;
    }
    for (const output of step.outputs) {
      const base = `${step.id}.${output.name}`;
      paths.add(base);
      const model = findModel(draft.models, output.model);
      if (model?.kind === 'object') {
        for (const field of model.fields) {
          paths.add(`${base}.${field.name}`);
        }
      }
    }
  }
  return [...paths];
}

export function portFor(
  ports: readonly WorkflowPort[] | undefined,
  name: string,
): WorkflowPort | undefined {
  return ports?.find((port) => port.name === name);
}

export function renameStepInDraft(
  draft: BuilderDraft,
  oldId: string,
  newId: string,
): BuilderDraft {
  if (!oldId || !newId || oldId === newId) {
    return draft;
  }
  return {
    ...draft,
    outputs: draft.outputs.map((output) =>
      output.from === oldId || output.from.startsWith(`${oldId}.`)
        ? { ...output, from: `${newId}${output.from.slice(oldId.length)}` }
        : output,
    ),
    steps: draft.steps.map((step) => ({
      ...step,
      dependsOn: step.dependsOn.map((dependency) =>
        dependency === oldId ? newId : dependency,
      ),
      inputs: step.inputs.map((input) =>
        input.from &&
        (input.from === oldId || input.from.startsWith(`${oldId}.`))
          ? {
              ...input,
              from: `${newId}${input.from.slice(oldId.length)}`,
            }
          : input,
      ),
      when:
        step.when &&
        (step.when.startsWith(`${oldId}.`) || step.when === oldId)
          ? `${newId}${step.when.slice(oldId.length)}`
          : step.when,
    })),
  };
}

export function changeStepIdInDraft(
  draft: BuilderDraft,
  stepIndex: number,
  value: string,
): BuilderDraft {
  const oldId = draft.steps[stepIndex].id;
  const nextDraft = renameStepInDraft(draft, oldId, value);
  return {
    ...nextDraft,
    steps: nextDraft.steps.map((item, index) =>
      index === stepIndex ? { ...item, id: value } : item,
    ),
  };
}

export function updateStepInDraft(
  draft: BuilderDraft,
  stepIndex: number,
  patch: Partial<WorkflowStep>,
): BuilderDraft {
  return {
    ...draft,
    steps: draft.steps.map((item, index) =>
      index === stepIndex ? { ...item, ...patch } : item,
    ),
  };
}

export function updateConfigurationInDraft(
  draft: BuilderDraft,
  stepIndex: number,
  name: string,
  value: string,
): BuilderDraft {
  const step = draft.steps[stepIndex];
  const next = { ...(step.configuration ?? {}) };
  if (value === '') {
    delete next[name];
  } else {
    next[name] = value;
  }
  return updateStepInDraft(draft, stepIndex, { configuration: next });
}

export function applyConditionToDraft(
  draft: BuilderDraft,
  stepIndex: number,
  nextWhen: string | null,
): BuilderDraft {
  const step = draft.steps[stepIndex];
  let nextDependencies = [...step.dependsOn];
  const source = conditionSourceStep(nextWhen);
  if (
    source &&
    source !== step.id &&
    draft.steps.some((item) => item.id === source) &&
    !nextDependencies.includes(source) &&
    !wouldCreateDependencyCycle(draft.steps, step.id, source)
  ) {
    nextDependencies = [...nextDependencies, source];
  }
  return updateStepInDraft(draft, stepIndex, {
    when: nextWhen,
    dependsOn: nextDependencies,
  });
}

export function modelOptionsForKind(
  draft: BuilderDraft,
  kind: string | null,
): string[] {
  const models = draft.models.filter(
    (model) => !kind || model.kind === kind,
  );
  return models.map((model) => model.path);
}

export function missingPorts(
  ports: readonly WorkflowPort[],
  assigned: readonly { name: string }[],
  required: boolean,
): WorkflowPort[] {
  return ports.filter(
    (port) =>
      port.required === required &&
      !assigned.some((item) => item.name === port.name),
  );
}
