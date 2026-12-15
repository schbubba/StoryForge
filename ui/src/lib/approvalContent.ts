import {
  ApiError,
  api,
  type ArtifactFamily,
  type ArtifactVersionSummary,
  type WorkflowDetail,
} from '../api/client';
import type { ApprovalItem } from './approvals';
import { loadProjectFamilies } from './artifactFamilies';
import { errorMessage } from './format';

export interface ApprovalInputContent {
  name: string;
  label: string;
  status: 'ready' | 'unavailable' | 'error';
  text?: string;
  message?: string;
  requestId?: string | null;
}

export interface ApprovalReviewData {
  workflow: WorkflowDetail | null;
  inputs: ApprovalInputContent[];
  error: unknown | null;
}

/** The source step from a package input expression like `collect.result`. */
export const sourceStepFor = (from: string | null | undefined) => {
  const value = from?.trim();
  if (!value) {
    return null;
  }
  const dot = value.indexOf('.');
  if (dot <= 0 || dot === value.length - 1) {
    return null;
  }
  const stepId = value.slice(0, dot);
  return stepId === 'inputs' ? null : stepId;
};

/** Pick the newest artifact version a run produced for one source step. */
export const findInputVersion = (
  families: ArtifactFamily[],
  runId: string,
  stepId: string,
): { artifactId: string; version: ArtifactVersionSummary } | null => {
  let best: { artifactId: string; version: ArtifactVersionSummary } | null = null;
  for (const family of families) {
    if (family.artifactType === 'upload') {
      continue;
    }
    for (const version of family.versions) {
      if (version.runId !== runId || version.stepId !== stepId) {
        continue;
      }
      if (!best || version.version > best.version.version) {
        best = { artifactId: family.artifactId, version };
      }
    }
  }
  return best;
};

export const canPreviewContent = (mediaType: string) =>
  mediaType.startsWith('text/') ||
  mediaType === 'application/json' ||
  mediaType.endsWith('+json') ||
  mediaType === 'image/svg+xml';

export const formatApprovalContent = (mediaType: string, text: string) => {
  if (mediaType === 'application/json' || mediaType.endsWith('+json')) {
    try {
      return JSON.stringify(JSON.parse(text), null, 2);
    } catch {
      return text;
    }
  }
  return text;
};

const INPUT_LABELS: Record<string, string> = {
  subject: 'Subject',
  cover: 'Cover',
  readme: 'README',
};

export const inputLabel = (name: string) => {
  const known = INPUT_LABELS[name.toLowerCase()];
  if (known) {
    return known;
  }
  const words = name.replace(/[_-]+/g, ' ').trim();
  return words ? words[0].toUpperCase() + words.slice(1) : 'Input';
};

const unavailable = (
  name: string,
  message: string,
): ApprovalInputContent => ({
  name,
  label: inputLabel(name),
  status: 'unavailable',
  message,
});

/**
 * Resolve the approval step's displayed inputs to the run's project artifacts.
 * Content is read through the public artifact API; no package or filesystem
 * metadata is returned for display.
 */
export const loadApprovalReview = async (
  item: ApprovalItem,
): Promise<ApprovalReviewData> => {
  const projectId = item.run.projectId ?? item.project.projectId;
  const [workflowResult, familiesResult] = await Promise.allSettled([
    api.getWorkflow(item.run.workflowId, item.run.workflowVersion),
    projectId ? loadProjectFamilies(projectId) : Promise.resolve([]),
  ]);

  const workflow =
    workflowResult.status === 'fulfilled' ? workflowResult.value : null;
  const families =
    familiesResult.status === 'fulfilled' ? familiesResult.value : [];
  let error: unknown | null = null;
  if (workflowResult.status === 'rejected') {
    error = workflowResult.reason;
  } else if (familiesResult.status === 'rejected') {
    error = familiesResult.reason;
  }

  const step = workflow?.steps.find(
    (candidate) => candidate.id === item.approval.stepId,
  );
  const stepInputs = step?.inputs ?? [];
  const pendingNames = item.run.pendingInputs ?? [];
  const names: string[] = [];
  for (const input of stepInputs) {
    if (!names.includes(input.name)) {
      names.push(input.name);
    }
  }
  for (const name of pendingNames) {
    if (!names.includes(name)) {
      names.push(name);
    }
  }
  const sourceByName = new Map(
    stepInputs.map((input) => [input.name, input.from]),
  );

  const inputs = await Promise.all(
    names.map(async (name): Promise<ApprovalInputContent> => {
      if (!projectId) {
        return unavailable(name, 'This run has no project, so content is not available.');
      }
      const from = sourceByName.get(name);
      if (!from) {
        return unavailable(
          name,
          'The input source is not listed for this approval step.',
        );
      }
      const sourceStep = sourceStepFor(from);
      if (!sourceStep) {
        return unavailable(
          name,
          'This input comes from the run inputs, which are not shown here.',
        );
      }
      if (familiesResult.status === 'rejected') {
        return unavailable(
          name,
          'Project artifacts could not be loaded for this input.',
        );
      }
      const found = findInputVersion(families, item.run.runId, sourceStep);
      if (!found) {
        return unavailable(
          name,
          'No content was found for this input in the run.',
        );
      }
      try {
        const detail = await api.getArtifactVersion(
          projectId,
          found.artifactId,
          found.version.version,
        );
        const mediaType = detail.mediaType ?? '';
        if (!canPreviewContent(mediaType)) {
          return unavailable(
            name,
            mediaType
              ? `Preview is not available for ${mediaType}.`
              : 'This content cannot be previewed.',
          );
        }
        if (!detail.contentLink) {
          return unavailable(name, 'No content link is available for this input.');
        }
        const text = await api.artifactContent(detail.contentLink);
        return {
          name,
          label: inputLabel(name),
          status: 'ready',
          text: formatApprovalContent(mediaType, text),
        };
      } catch (cause) {
        return {
          name,
          label: inputLabel(name),
          status: 'error',
          message: errorMessage(cause),
          requestId: cause instanceof ApiError ? cause.requestId : null,
        };
      }
    }),
  );

  return { workflow, inputs, error };
};

/** The next steps that directly depend on an approved step, in package order. */
export const nextStepNames = (
  workflow: WorkflowDetail | null,
  approvalStepId: string,
  decision: 'approved' | 'rejected',
): string[] => {
  if (!workflow || decision !== 'approved') {
    return [];
  }
  return workflow.steps
    .filter((step) => step.dependsOn.includes(approvalStepId))
    .map((step) => step.id);
};
