import {
  ApiError,
  api,
  type ProjectApproval,
  type ProjectSummary,
  type WorkflowRunDetail,
} from '../api/client';

export interface ApprovalItem {
  approval: ProjectApproval;
  project: ProjectSummary;
  run: WorkflowRunDetail;
  waitingSince: string;
}

export interface ApprovalQueueResult {
  items: ApprovalItem[];
  staleCount: number;
  unavailableCount: number;
}

/** A stable key for one waiting step; a re-opened gate can change the attempt. */
export const approvalId = (runId: string, stepId: string) =>
  `${runId}:${stepId}`;

export const approvalItemKey = (item: {
  runId: string;
  stepId: string;
  attempt: number;
}) => `${item.runId}:${item.stepId}:${item.attempt}`;

const listAllProjects = async (): Promise<ProjectSummary[]> => {
  const projects: ProjectSummary[] = [];
  let offset = 0;
  for (let page = 0; page < 50; page += 1) {
    const next = await api.listProjects(true, 200, offset);
    projects.push(...next);
    if (next.length < 200) {
      break;
    }
    offset += next.length;
  }
  return projects;
};

/**
 * Collect every waiting approval across active and archived projects, then sort
 * by the time the run entered its waiting state (oldest first).
 */
export const loadApprovalQueue = async (): Promise<ApprovalQueueResult> => {
  const projects = await listAllProjects();
  const queues = await Promise.all(
    projects.map(async (project) => {
      const approvals = await api.listProjectApprovals(project.projectId);
      return approvals.map((approval) => ({ project, approval }));
    }),
  );
  const entries = queues.flat();
  const details = await Promise.allSettled(
    entries.map((entry) => api.getRun(entry.approval.runId)),
  );

  const items: ApprovalItem[] = [];
  let staleCount = 0;
  let unavailableCount = 0;
  details.forEach((result, index) => {
    const entry = entries[index];
    if (result.status === 'rejected') {
      if (result.reason instanceof ApiError && result.reason.status === 404) {
        staleCount += 1;
      } else {
        unavailableCount += 1;
      }
      return;
    }
    const run = result.value;
    if (
      run.status !== 'waiting_for_approval' ||
      run.pendingStepId !== entry.approval.stepId
    ) {
      staleCount += 1;
      return;
    }
    items.push({
      ...entry,
      run,
      waitingSince: run.updatedAt,
    });
  });

  items.sort((left, right) => {
    const leftTime = Date.parse(left.waitingSince);
    const rightTime = Date.parse(right.waitingSince);
    if (
      Number.isFinite(leftTime) &&
      Number.isFinite(rightTime) &&
      leftTime !== rightTime
    ) {
      return leftTime - rightTime;
    }
    const byAge = right.approval.ageSeconds - left.approval.ageSeconds;
    if (byAge !== 0) {
      return byAge;
    }
    return (
      left.approval.runId.localeCompare(right.approval.runId) ||
      left.approval.stepId.localeCompare(right.approval.stepId)
    );
  });

  return { items, staleCount, unavailableCount };
};
