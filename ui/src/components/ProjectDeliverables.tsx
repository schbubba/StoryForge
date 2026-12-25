import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import {
  api,
  type ArtifactFamily,
  type WorkflowDetail,
  type WorkflowRunSummary,
} from '../api/client';
import {
  projectDeliverableRows,
  uniqueProjectWorkflows,
  workflowKey,
  workflowOutputs,
} from '../lib/deliverables';
import { DeliverableList } from './DeliverableList';
import { EmptyState, ErrorNotice, LoadingState, errorState, type ErrorState } from './Feedback';

function workflowSignature(runs: WorkflowRunSummary[]) {
  return JSON.stringify(
    uniqueProjectWorkflows(runs).map((item) =>
      workflowKey(item.workflowId, item.workflowVersion),
    ),
  );
}

export function ProjectDeliverables({
  projectId,
  runs,
  artifacts,
}: {
  projectId: string;
  runs: WorkflowRunSummary[];
  artifacts: ArtifactFamily[];
}) {
  const [workflows, setWorkflows] = useState<WorkflowDetail[] | null>(null);
  const [error, setError] = useState<ErrorState | null>(null);
  const [loading, setLoading] = useState(false);
  const [reloadToken, setReloadToken] = useState(0);
  const signature = workflowSignature(runs);

  useEffect(() => {
    let active = true;
    if (signature === '') {
      setWorkflows([]);
      setError(null);
      setLoading(false);
      return undefined;
    }
    const refs = uniqueProjectWorkflows(runs);
    setLoading(true);
    setError(null);
    Promise.all(
      refs.map((item) => api.getWorkflow(item.workflowId, item.workflowVersion)),
    )
      .then((details) => {
        if (active) {
          setWorkflows(details.filter((detail) => Array.isArray(detail.outputs)));
        }
      })
      .catch((cause: unknown) => {
        if (active) {
          setError(errorState(cause, () => setReloadToken((value) => value + 1)));
        }
      })
      .finally(() => {
        if (active) {
          setLoading(false);
        }
      });
    return () => {
      active = false;
    };
  }, [projectId, signature, reloadToken]);

  const reportingLink = (
    <p className="muted small">
      <Link
        to={`/projects/${encodeURIComponent(projectId)}#project-reports`}
      >
        Open project reports
      </Link>
    </p>
  );
  if (runs.length === 0) {
    return (
      <div className="project-deliverables">
        {reportingLink}
        <EmptyState>
          No workflow runs yet. Start a run to declare and produce project
          deliverables.
        </EmptyState>
      </div>
    );
  }
  if (loading && workflows === null && error === null) {
    return (
      <div className="project-deliverables">
        {reportingLink}
        <LoadingState label="Loading project deliverables…" />
      </div>
    );
  }
  if (error !== null) {
    return (
      <div className="project-deliverables">
        {reportingLink}
        <ErrorNotice error={error} />
      </div>
    );
  }
  if (workflows !== null && workflows.length === 0) {
    return (
      <div className="project-deliverables">
        {reportingLink}
        <EmptyState>
          The workflows in this project do not declare final deliverables.
        </EmptyState>
      </div>
    );
  }
  return (
    <div className="project-deliverables" aria-busy={loading}>
      {reportingLink}
      {workflows?.map((workflow) => {
        const rows = projectDeliverableRows(workflow, artifacts, runs);
        return (
          <section
            key={workflowKey(workflow.id, workflow.version)}
            className="deliverable-workflow"
          >
            <h3>
              {workflow.name} {workflow.id}@{workflow.version}
            </h3>
            {workflowOutputs(workflow).length === 0 ? (
              <p className="muted small">
                This workflow declares no final deliverables.
              </p>
            ) : (
              <DeliverableList projectId={projectId} rows={rows} />
            )}
          </section>
        );
      })}
    </div>
  );
}
