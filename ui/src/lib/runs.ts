import type {
  WorkflowRunAttempt,
  WorkflowRunDetail,
  WorkflowRunStep,
} from '../api/client';
import { oneLine } from './format';

export type RecoveryAction =
  | {
      kind: 'retry-run';
      label: string;
      explanation: string;
    }
  | {
      kind: 'retry-step';
      stepId: string;
      label: string;
      explanation: string;
    }
  | {
      kind: 'resume';
      label: string;
      explanation: string;
    }
  | {
      kind: 'none';
      explanation: string;
    };

/** Pick the recovery action the host can accept for the current run state. */
export function recoveryFor(
  run: WorkflowRunDetail,
  attempts: WorkflowRunAttempt[],
): RecoveryAction {
  if (run.status === 'failed') {
    const failedStep = run.steps.find((step) => step.status === 'failed');
    if (failedStep) {
      return {
        kind: 'retry-step',
        stepId: failedStep.stepId,
        label: `Retry failed step ${failedStep.stepId}`,
        explanation: `Step ${failedStep.stepId} failed. Retry it to continue the run.`,
      };
    }
    if (attempts.length === 0) {
      return {
        kind: 'retry-run',
        label: 'Retry run',
        explanation: 'This run failed before its first step. Retry the run to queue it again.',
      };
    }
    return {
      kind: 'none',
      explanation:
        'This run failed after a step attempt was recorded, and no failed step is available to retry.',
    };
  }

  if (run.status === 'queued' || run.status === 'running') {
    return {
      kind: 'resume',
      label: 'Resume interrupted run',
      explanation:
        'Use Resume if this run was interrupted. The host refuses when the run is active on this host or another host.',
    };
  }

  if (run.status === 'waiting_for_approval') {
    return {
      kind: 'none',
      explanation:
        'This run is waiting for approval. Approve or reject the step; a waiting run cannot resume.',
    };
  }

  if (run.status === 'succeeded') {
    return {
      kind: 'none',
      explanation: 'This run finished successfully. No recovery action is available.',
    };
  }

  if (run.status === 'cancelled') {
    return {
      kind: 'none',
      explanation: 'This run was cancelled. Start a new run from the workflow catalog.',
    };
  }

  return {
    kind: 'none',
    explanation: 'No recovery action is available for this run.',
  };
}

/** A readable duration for a step attempt. */
export function durationText(
  startedAt: string | null | undefined,
  finishedAt: string | null | undefined,
): string {
  if (!startedAt) {
    return '—';
  }
  if (!finishedAt) {
    return 'In progress';
  }
  const start = Date.parse(startedAt);
  const finish = Date.parse(finishedAt);
  if (!Number.isFinite(start) || !Number.isFinite(finish) || finish < start) {
    return '—';
  }
  const ms = finish - start;
  if (ms < 1000) {
    return `${ms} ms`;
  }
  if (ms < 60000) {
    return `${(ms / 1000).toFixed(1)} s`;
  }
  const minutes = Math.floor(ms / 60000);
  const seconds = Math.floor((ms % 60000) / 1000);
  return `${minutes}m ${seconds}s`;
}

/** Fill timing fields when only the run's latest step rows are available. */
export function attemptsFromSteps(
  steps: WorkflowRunStep[],
): WorkflowRunAttempt[] {
  return steps.map((step) => ({
    ...step,
    startedAt: null,
    finishedAt: null,
  }));
}

export const batchIsActive = (status: string) =>
  status === 'queued' || status === 'running';

/** Mirrors the host: a batch is finished unless children can still be cancelled. */
export const batchCanCancel = (status: string) =>
  !['succeeded', 'failed', 'cancelled', 'partial'].includes(status);

/** Show only known, safe fields from an event payload as a short detail line. */
export function eventDetail(payload: string): string | null {
  if (!payload) {
    return null;
  }
  let data: unknown;
  try {
    data = JSON.parse(payload);
  } catch {
    return null;
  }
  if (data === null || typeof data !== 'object' || Array.isArray(data)) {
    return null;
  }
  const record = data as Record<string, unknown>;
  const parts: string[] = [];
  const add = (value: string) => {
    if (value) {
      parts.push(value);
    }
  };
  if (typeof record.stepId === 'string') {
    add(record.stepId);
  }
  if (typeof record.attempt === 'number') {
    add(`attempt ${record.attempt}`);
  }
  if (typeof record.status === 'string') {
    add(record.status);
  }
  if (typeof record.passed === 'boolean') {
    add(record.passed ? 'passed' : 'failed');
  }
  if (typeof record.decision === 'string') {
    add(record.decision);
  }
  if (typeof record.actor === 'string') {
    add(`by ${record.actor}`);
  }
  if (typeof record.retrying === 'boolean') {
    add(record.retrying ? 'retrying' : 'stopped');
  }
  if (
    typeof record.retriesUsed === 'number' &&
    typeof record.maxRetries === 'number'
  ) {
    add(`retry ${record.retriesUsed} of ${record.maxRetries}`);
  }
  if (typeof record.summary === 'string' && record.summary.trim()) {
    add(oneLine(record.summary));
  }
  if (record.invalidInput === true) {
    add('invalid input');
  }
  if (Array.isArray(record.diagnostics)) {
    const first = record.diagnostics.find(
      (item): item is string => typeof item === 'string' && item.trim().length > 0,
    );
    if (first) {
      add(oneLine(first));
    }
  }
  return parts.length > 0 ? parts.join(' · ') : null;
}
