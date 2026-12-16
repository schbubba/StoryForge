import { api, type WorkflowRunSummary } from '../api/client';

const MAX_RUN_PAGES = 50;

/** Load every project run page so deliverables see all workflow versions. */
export const loadProjectRuns = async (
  projectId: string,
  pageSize = 200,
): Promise<WorkflowRunSummary[]> => {
  const runs: WorkflowRunSummary[] = [];
  const seen = new Set<string>();
  for (let pageIndex = 0; pageIndex < MAX_RUN_PAGES; pageIndex += 1) {
    const page = await api.listProjectRuns(
      projectId,
      pageSize,
      pageIndex * pageSize,
    );
    if (page.length === 0) {
      break;
    }
    let added = 0;
    for (const run of page) {
      if (!seen.has(run.runId)) {
        seen.add(run.runId);
        runs.push(run);
        added += 1;
      }
    }
    if (page.length < pageSize || added === 0) {
      break;
    }
  }
  return runs;
};
