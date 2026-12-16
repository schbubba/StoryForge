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

export function latestProjectVersionForOutput(
  workflowId: string,
  workflowVersion: string,
  from: string,
  artifacts: ArtifactFamily[],
  runs: WorkflowRunSummary[],
): DeliverableVersionLink | null {
  const stepId = outputSourceStep(from);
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
  const familyId = `${workflowId}:${stepId}`;
  const candidates: ArtifactVersionSummary[] = [];
  for (const family of artifacts) {
    if (family.artifactType === 'upload') {
      continue;
    }
    const matchesSourceRun = family.versions.some(
      (version) => version.stepId === stepId && runIds.has(version.runId),
    );
    if (family.artifactId !== familyId && !matchesSourceRun) {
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
  if (!latest) {
    return null;
  }
  return {
    artifactId: latest.artifactId,
    version: latest.version,
    runId: latest.artifactType === 'revision' ? null : latest.runId,
  };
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
      output.from,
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
  const exact = candidates.find(
    ({ version }) =>
      version.contentHash !== undefined &&
      version.contentHash !== null &&
      version.contentHash === artifact.artifactId,
  );
  const chosen = exact ?? candidates[0];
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
    const matching = runArtifacts.filter((artifact) => {
      const names = Array.isArray(artifact.outputs) ? artifact.outputs : [];
      return (
        names.includes(output.name) ||
        (names.length === 0 && stepId !== null && artifact.stepId === stepId)
      );
    });
    const unique = new Map<string, DeliverableVersionLink>();
    for (const artifact of matching) {
      const version = findProjectVersionForArtifact(
        runId,
        artifact,
        projectArtifacts,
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
