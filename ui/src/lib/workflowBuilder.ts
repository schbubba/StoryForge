import type { components } from '../api/generated/schema';
import type {
  BuilderDraft,
  BuilderDraftContent,
  BuilderExport,
  BuilderTestRunRequest,
  BuilderDiagnostic,
} from '../api/workflowBuilderApi';

export type WorkflowContracts =
  components['schemas']['WorkflowContractsResponse'];
export type WorkflowStepType = components['schemas']['WorkflowStepType'];
export type WorkflowStep = components['schemas']['WorkflowStep'];
export type WorkflowStepInput = components['schemas']['WorkflowStepInput'];
export type WorkflowStepOutput = components['schemas']['WorkflowStepOutput'];
export type WorkflowModel = components['schemas']['WorkflowModel'];
export type WorkflowModelField = components['schemas']['WorkflowModelField'];
export type WorkflowInput = components['schemas']['WorkflowInput'];
export type WorkflowOutput = components['schemas']['WorkflowOutput'];
export type WorkflowPort = components['schemas']['WorkflowPort'];
export type WorkflowConfiguration =
  components['schemas']['WorkflowConfiguration'];
export type WorkflowPackageSummary =
  components['schemas']['WorkflowPackageSummary'];
export type WorkflowPackageDetail =
  components['schemas']['WorkflowPackageDetail'];

export function draftContent(draft: BuilderDraft): BuilderDraftContent {
  return {
    schema: draft.schema,
    id: draft.id,
    name: draft.name,
    version: draft.version,
    description: draft.description,
    category: draft.category,
    subcategory: draft.subcategory,
    metadata: draft.metadata,
    requiredCapabilities: draft.requiredCapabilities,
    inputs: draft.inputs,
    outputs: draft.outputs,
    models: draft.models,
    steps: draft.steps,
  };
}

export function modelPathForId(id: string): string {
  const trimmed = id.trim();
  return trimmed ? `models/${trimmed}.yaml` : '';
}

export function uniqueId(
  prefix: string,
  existing: readonly string[],
): string {
  const known = new Set(existing.map((value) => value.trim()));
  if (!known.has(prefix)) {
    return prefix;
  }
  let index = 2;
  while (known.has(`${prefix}-${index}`)) {
    index += 1;
  }
  return `${prefix}-${index}`;
}

export function findModel(
  models: readonly WorkflowModel[],
  path: string | null | undefined,
): WorkflowModel | undefined {
  return models.find((model) => model.path === path);
}

export function kindForModelPath(
  models: readonly WorkflowModel[],
  path: string | null | undefined,
): string | null {
  return findModel(models, path)?.kind ?? null;
}

export function modelForKind(
  models: readonly WorkflowModel[],
  kind: string,
): string {
  return models.find((model) => model.kind === kind)?.path ?? '';
}

export function stepTypeKey(type: { id: string; version: string }): string {
  return `${type.id}@${type.version}`;
}

export function findStepType(
  contracts: WorkflowContracts | null,
  typeId: string,
  version: string,
): WorkflowStepType | undefined {
  return contracts?.stepTypes.find(
    (type) => type.id === typeId && type.version === version,
  );
}

export function capabilityDeclarations(
  type: WorkflowStepType,
  contracts: WorkflowContracts | null,
): string[] {
  return type.execution.capabilities.map((capabilityId) => {
    const known = contracts?.capabilities.find(
      (capability) => capability.id === capabilityId,
    );
    return known ? `${known.id}@${known.version}` : `${capabilityId}@1.0.0`;
  });
}

export function withCapabilities(
  current: readonly string[],
  additions: readonly string[],
): string[] {
  return [...new Set([...current, ...additions])];
}

export interface ConnectionOption {
  value: string;
  label: string;
  model: string;
  kind: string;
}

/** Valid source options for one step input port of the given kind. */
export function connectionOptions(
  draft: BuilderDraft,
  currentStepId: string,
  portKind: string,
): { inputs: ConnectionOption[]; stepOutputs: ConnectionOption[] } {
  const inputs = draft.inputs.flatMap((input) => {
    const model = findModel(draft.models, input.model);
    if (!model || model.kind !== portKind) {
      return [];
    }
    return [
      {
        value: `inputs.${input.name}`,
        label: `inputs.${input.name}`,
        model: input.model,
        kind: model.kind,
      },
    ];
  });

  const stepOutputs: ConnectionOption[] = [];
  for (const step of draft.steps) {
    if (step.id === currentStepId) {
      continue;
    }
    for (const output of step.outputs) {
      const model = findModel(draft.models, output.model);
      if (!model || model.kind !== portKind) {
        continue;
      }
      stepOutputs.push({
        value: `${step.id}.${output.name}`,
        label: `${step.id}.${output.name}`,
        model: output.model,
        kind: model.kind,
      });
    }
  }

  return { inputs, stepOutputs };
}

/** True when adding "current -> dependency" would create a cycle. */
export function wouldCreateDependencyCycle(
  steps: readonly WorkflowStep[],
  stepId: string,
  dependencyId: string,
): boolean {
  if (stepId === dependencyId) {
    return true;
  }
  const byId = new Map(steps.map((step) => [step.id, step]));
  const seen = new Set<string>();
  const stack = [dependencyId];
  while (stack.length > 0) {
    const current = stack.pop()!;
    if (current === stepId) {
      return true;
    }
    if (seen.has(current)) {
      continue;
    }
    seen.add(current);
    const step = byId.get(current);
    if (step) {
      stack.push(...step.dependsOn);
    }
  }
  return false;
}

/** Dependencies that are implied by step inputs or conditions. */
export function impliedDependencies(step: WorkflowStep): string[] {
  const result = new Set<string>();
  for (const input of step.inputs) {
    const from = input.from?.trim();
    if (!from || from.startsWith('inputs.')) {
      continue;
    }
    const stepId = from.split('.')[0]?.trim();
    if (stepId) {
      result.add(stepId);
    }
  }
  if (step.when) {
    const source = step.when.trim().split(/[.\s<>=!]/)[0]?.trim();
    if (source && !source.startsWith('inputs.')) {
      result.add(source);
    }
  }
  return [...result];
}

export function conditionSourceStep(when: string | null | undefined): string {
  if (!when) {
    return '';
  }
  const source = when.trim().split(/[.\s<>=!]/)[0]?.trim() ?? '';
  return source.startsWith('inputs.') ? '' : source;
}

export function conditionSourceOptions(
  draft: BuilderDraft,
  currentStepId: string,
): string[] {
  return draft.steps
    .filter((step) => step.id !== currentStepId)
    .flatMap((step) =>
      step.outputs.map((output) => `${step.id}.${output.name}`),
    );
}

export interface ExecutionOrderItem {
  step: WorkflowStep;
  position: number | null;
  waitFor: string[];
}

export function executionOrder(steps: readonly WorkflowStep[]): {
  items: ExecutionOrderItem[];
  cycleIds: string[];
} {
  const byId = new Map(steps.map((step) => [step.id, step]));
  const indegree = new Map<string, number>();
  const dependents = new Map<string, string[]>();
  for (const step of steps) {
    indegree.set(step.id, 0);
    dependents.set(step.id, []);
  }
  for (const step of steps) {
    for (const dependency of new Set(step.dependsOn)) {
      if (!byId.has(dependency) || dependency === step.id) {
        continue;
      }
      indegree.set(step.id, (indegree.get(step.id) ?? 0) + 1);
      dependents.get(dependency)!.push(step.id);
    }
  }

  const ordered: WorkflowStep[] = [];
  const remaining = [...steps];
  while (remaining.length > 0) {
    const ready = remaining
      .filter((step) => (indegree.get(step.id) ?? 0) === 0)
      .sort(
        (left, right) =>
          steps.indexOf(left) - steps.indexOf(right),
      );
    if (ready.length === 0) {
      break;
    }
    const next = ready[0];
    remaining.splice(remaining.indexOf(next), 1);
    ordered.push(next);
    for (const dependent of dependents.get(next.id) ?? []) {
      indegree.set(dependent, (indegree.get(dependent) ?? 0) - 1);
    }
  }

  const cycleIds = remaining.map((step) => step.id);
  const orderedItems: ExecutionOrderItem[] = ordered.map((step, index) => ({
    step,
    position: index + 1,
    waitFor: step.dependsOn,
  }));
  const cycleItems: ExecutionOrderItem[] = remaining.map((step) => ({
    step,
    position: null,
    waitFor: step.dependsOn,
  }));
  return { items: [...orderedItems, ...cycleItems], cycleIds };
}

export function skeletonForModel(model: WorkflowModel | undefined): unknown {
  if (!model?.fields?.length) {
    return {};
  }
  const result: Record<string, unknown> = {};
  for (const field of model.fields) {
    if (field.type === 'string') {
      result[field.name] = '';
    } else if (field.type === 'integer' || field.type === 'number') {
      result[field.name] = 0;
    } else if (field.type === 'boolean') {
      result[field.name] = false;
    } else if (field.type === 'array') {
      result[field.name] = [];
    } else if (field.type === 'object') {
      result[field.name] = {};
    } else {
      result[field.name] = {};
    }
  }
  return result;
}

export function initialTestInputText(draft: BuilderDraft): Record<string, string> {
  const values: Record<string, string> = {};
  for (const input of draft.inputs) {
    const model = findModel(draft.models, input.model);
    if (model?.kind === 'text') {
      values[input.name] = '';
    } else {
      values[input.name] = JSON.stringify(skeletonForModel(model), null, 2);
    }
  }
  return values;
}

export function buildTestInputs(
  draft: BuilderDraft,
  texts: Record<string, string>,
): { inputs?: Record<string, unknown>; errors: Record<string, string> } {
  const inputs: Record<string, unknown> = {};
  const errors: Record<string, string> = {};
  for (const input of draft.inputs) {
    const raw = texts[input.name] ?? '';
    if (!raw.trim()) {
      if (input.required) {
        errors[input.name] = `Input "${input.name}" is required.`;
      }
      continue;
    }
    const model = findModel(draft.models, input.model);
    if (model?.kind === 'text') {
      inputs[input.name] = raw;
      continue;
    }
    let parsed: unknown;
    try {
      parsed = JSON.parse(raw);
    } catch {
      errors[input.name] = `Input "${input.name}" is not valid JSON.`;
      continue;
    }
    if (
      (model?.kind === 'object' || model?.kind === 'binary') &&
      (parsed === null || typeof parsed !== 'object' || Array.isArray(parsed))
    ) {
      errors[input.name] = `Input "${input.name}" must be a JSON object.`;
      continue;
    }
    inputs[input.name] = parsed;
  }
  return Object.keys(errors).length > 0 ? { errors } : { inputs, errors };
}

export function testRequest(
  projectId: string,
  inputs: Record<string, unknown>,
): BuilderTestRunRequest {
  return { projectId, inputs };
}

export function bytesToBase64(bytes: Uint8Array): string {
  let binary = '';
  const chunk = 0x8000;
  for (let index = 0; index < bytes.length; index += chunk) {
    binary += String.fromCharCode(...bytes.subarray(index, index + chunk));
  }
  return btoa(binary);
}

export async function fileToBase64(file: File): Promise<string> {
  const buffer = await file.arrayBuffer();
  return bytesToBase64(new Uint8Array(buffer));
}

export function downloadExport(exported: BuilderExport): void {
  const binary = atob(exported.contentBase64);
  const bytes = new Uint8Array(binary.length);
  for (let index = 0; index < binary.length; index += 1) {
    bytes[index] = binary.charCodeAt(index);
  }
  const blob = new Blob([bytes], {
    type: exported.contentType || 'application/octet-stream',
  });
  const url = URL.createObjectURL(blob);
  const anchor = document.createElement('a');
  anchor.href = url;
  anchor.download = exported.fileName;
  document.body.appendChild(anchor);
  anchor.click();
  anchor.remove();
  URL.revokeObjectURL(url);
}

export function diagnosticsForStep(
  diagnostics: readonly BuilderDiagnostic[],
  stepId: string,
): BuilderDiagnostic[] {
  return diagnostics.filter(
    (diagnostic) => diagnostic.stepId === stepId && stepId.length > 0,
  );
}

export function diagnosticsForModel(
  diagnostics: readonly BuilderDiagnostic[],
  modelId: string,
): BuilderDiagnostic[] {
  return diagnostics.filter(
    (diagnostic) => diagnostic.modelId === modelId && modelId.length > 0,
  );
}

export function topLevelDiagnostics(
  diagnostics: readonly BuilderDiagnostic[],
): BuilderDiagnostic[] {
  return diagnostics.filter(
    (diagnostic) =>
      !diagnostic.stepId &&
      !diagnostic.modelId,
  );
}

export function apiDiagnosticsToBuilder(
  diagnostics: readonly components['schemas']['WorkflowDiagnostic'][],
): BuilderDiagnostic[] {
  return diagnostics.map((diagnostic) => ({
    code: diagnostic.code,
    severity: 'error',
    message: diagnostic.message,
    file: diagnostic.file ?? null,
    stepId: null,
    modelId: null,
  }));
}
