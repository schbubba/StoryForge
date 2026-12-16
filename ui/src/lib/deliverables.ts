import type {
  ArtifactFamily,
  ArtifactVersionSummary,
  WorkflowDetail,
  WorkflowRunArtifact,
  WorkflowRunSummary,
} from '../api/client';

export interface DeliverableVersionLink {
  artifactId: string;
  version: number | null;
  runId: string | null;
  attempt?: number;
}

export interface DeliverableRow {
  name: string;
  model: string;
  from: string;
  versions: DeliverableVersionLink[];
}

export interface ProjectWorkflowRef {
  workflowId: string;
  workflowVersion: string;
}

export interface ExportLineageSource {
  artifactId: string;
  version: number;
  runId: string | null;
}

export function workflowKey(workflowId: string, workflowVersion: string) {
  return `${workflowId}@${workflowVersion}`;
}

/** The source step of a declared output, or null for it reads run inputs. */
export function outputSourceStep(from: string): string | null {
  const dot = from.indexOf('.');
  if (dot <= 0) {
    return null;
  }
  const source = from.slice(0, dot);
  return source === 'inputs' ? null : source;
}

export function uniqueProjectWorkflows(
  runs: WorkflowRunSummary[],
): ProjectWorkflowRef[] {
  const seen = new Map<string, ProjectWorkflowRef>();
  for (const run of runs) {
    const key = workflowKey(run.workflowId, run.workflowVersion);
    if (!seen.has(key)) {
      seen.set(key, {
        workflowId: run.workflowId,
        workflowVersion: run.workflowVersion,
      });
    }
  }
  return [...seen.values()].sort((left, right) =>
    workflowKey(left.workflowId, left.workflowVersion).localeCompare(
      workflowKey(right.workflowId, right.workflowVersion),
    ),
  );
}

export function workflowOutputs(workflow: WorkflowDetail) {
  return Array.isArray(workflow.outputs) ? workflow.outputs : [];
}

function outputSourcePort(from: string): string | null {
  const dot = from.indexOf('.');
  if (dot <= 0 || dot === from.length - 1) {
    return null;
  }
  return from.slice(dot + 1);
}

function outputModelIsBinary(workflow: WorkflowDetail, output: { model: string }) {
  const models = Array.isArray(workflow.models) ? workflow.models : [];
  return models.some(
    (model) => model.path === output.model && model.kind === 'binary',
  );
}

function familyMatchesTarget(
  familyId: string,
  target: string,
  includeSlots: boolean,
) {
  return (
    familyId === target ||
    (includeSlots && familyId.startsWith(`${target}:`))
  );
}

interface FamilyTarget {
  id: string;
  includeSlots: boolean;
}

function outputFamilyTargets(
  workflow: WorkflowDetail,
  output: { from: string; model: string },
): FamilyTarget[] {
  const stepId = outputSourceStep(output.from);
  if (stepId === null) {
    return [];
  }
  const jsonFamily = `${workflow.id}:${stepId}`;
  if (!outputModelIsBinary(workflow, output)) {
    return [{ id: jsonFamily, includeSlots: false }];
  }
  const port = outputSourcePort(output.from);
  return [
    ...(port ? [{ id: `${jsonFamily}:${port}`, includeSlots: true }] : []),
    { id: jsonFamily, includeSlots: false },
  ];
}

export function latestProjectVersionForOutput(
  workflowId: string,
  workflowVersion: string,
  workflow: WorkflowDetail,
  output: { from: string; model: string },
  artifacts: ArtifactFamily[],
  runs: WorkflowRunSummary[],
): DeliverableVersionLink | null {
  const stepId = outputSourceStep(output.from);
  if (stepId === null) {
    return null;
  }
  const runIds = new Set(
    runs
      .filter(
        (run) =>
          run.workflowId === workflowId &&
          run.workflowVersion === workflowVersion,
      )
      .map((run) => run.runId),
  );
  const targets = outputFamilyTargets(workflow, output);
  for (const target of targets) {
    const candidates: ArtifactVersionSummary[] = [];
    for (const family of artifacts) {
      if (
        family.artifactType === 'upload' ||
        !familyMatchesTarget(
          family.artifactId,
          target.id,
          target.includeSlots,
        )
      ) {
        continue;
      }
      for (const version of family.versions) {
        const producedBySourceRun =
          version.stepId === stepId && runIds.has(version.runId);
        const revisionVersion = version.artifactType === 'revision';
        if (producedBySourceRun || revisionVersion) {
          candidates.push(version);
        }
      }
    }
    candidates.sort(
      (left, right) =>
        right.version - left.version ||
        right.createdAt.localeCompare(left.createdAt),
    );
    const latest = candidates[0];
    if (latest) {
      return {
        artifactId: latest.artifactId,
        version: latest.version,
        runId: latest.artifactType === 'revision' ? null : latest.runId,
      };
    }
  }
  return null;
}

export function projectDeliverableRows(
  workflow: WorkflowDetail,
  artifacts: ArtifactFamily[],
  runs: WorkflowRunSummary[],
): DeliverableRow[] {
  return workflowOutputs(workflow).map((output) => {
    const latest = latestProjectVersionForOutput(
      workflow.id,
      workflow.version,
      workflow,
      output,
      artifacts,
      runs,
    );
    return {
      name: output.name,
      model: output.model,
      from: output.from,
      versions: latest ? [latest] : [],
    };
  });
}

function findProjectVersionForArtifact(
  runId: string,
  artifact: WorkflowRunArtifact,
  artifacts: ArtifactFamily[],
  targets: FamilyTarget[],
): DeliverableVersionLink | null {
  const candidates: { version: ArtifactVersionSummary; family: ArtifactFamily }[] =
    [];
  for (const family of artifacts) {
    if (family.artifactType === 'upload') {
      continue;
    }
    for (const version of family.versions) {
      if (
        version.runId === runId &&
        version.stepId === artifact.stepId &&
        version.attempt === artifact.attempt
      ) {
        candidates.push({ version, family });
      }
    }
  }
  const targetPools = targets.map((target) =>
    candidates.filter(({ family }) =>
      familyMatchesTarget(family.artifactId, target.id, target.includeSlots),
    ),
  );
  const targeted = targetPools.flat();
  const matchesHash = ({ version }: { version: ArtifactVersionSummary }) =>
    version.contentHash !== undefined &&
    version.contentHash !== null &&
    version.contentHash === artifact.artifactId;
  const chosen =
    targeted.find(matchesHash) ??
    candidates.find(matchesHash) ??
    targetPools.find((pool) => pool.length > 0)?.[0] ??
    candidates[0];
  if (!chosen) {
    return null;
  }
  return {
    artifactId: chosen.version.artifactId,
    version: chosen.version.version,
    runId,
    attempt: artifact.attempt,
  };
}

export function runDeliverableRows(
  workflow: WorkflowDetail,
  runId: string,
  runArtifacts: WorkflowRunArtifact[],
  projectArtifacts: ArtifactFamily[],
): DeliverableRow[] {
  return workflowOutputs(workflow).map((output) => {
    const stepId = outputSourceStep(output.from);
    const isBinary = outputModelIsBinary(workflow, output);
    const targets = outputFamilyTargets(workflow, output);
    const explicit = runArtifacts.filter((artifact) => {
      const names = Array.isArray(artifact.outputs) ? artifact.outputs : [];
      return names.includes(output.name);
    });
    let matching = explicit;
    if (matching.length === 0) {
      const stepCandidates = runArtifacts.filter((artifact) => {
        const names = Array.isArray(artifact.outputs) ? artifact.outputs : [];
        return (
          names.length === 0 && stepId !== null && artifact.stepId === stepId
        );
      });
      const preferred = stepCandidates.filter((artifact) =>
        isBinary
          ? artifact.mediaType !== 'application/json'
          : artifact.mediaType === 'application/json',
      );
      matching = preferred.length > 0 ? preferred : stepCandidates;
    }
    const unique = new Map<string, DeliverableVersionLink>();
    for (const artifact of matching) {
      const version = findProjectVersionForArtifact(
        runId,
        artifact,
        projectArtifacts,
        targets,
      ) ?? {
        artifactId: artifact.artifactId,
        version: null,
        runId,
        attempt: artifact.attempt,
      };
      unique.set(
        `${artifact.stepId}:${artifact.attempt}:${artifact.artifactId}`,
        version,
      );
    }
    const versions = [...unique.values()].sort(
      (left, right) => (right.attempt ?? 0) - (left.attempt ?? 0),
    );
    return {
      name: output.name,
      model: output.model,
      from: output.from,
      versions,
    };
  });
}

export function exportLineageSources(
  artifacts: ArtifactFamily[],
): ExportLineageSource[] {
  const sources: ExportLineageSource[] = [];
  for (const family of artifacts) {
    const latest = [...family.versions].sort(
      (left, right) =>
        right.version - left.version ||
        right.createdAt.localeCompare(left.createdAt),
    )[0];
    if (!latest) {
      continue;
    }
    const noRunSource =
      latest.artifactType === 'upload' ||
      latest.artifactType === 'revision' ||
      !latest.runId;
    sources.push({
      artifactId: family.artifactId,
      version: latest.version,
      runId: noRunSource ? null : latest.runId,
    });
  }
  return sources.sort((left, right) =>
    left.artifactId.localeCompare(right.artifactId),
  );
}
