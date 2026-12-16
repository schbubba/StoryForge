import { useEffect, useState } from 'react';
import {
  api,
  type ArtifactFamily,
  type WorkflowDetail,
  type WorkflowRunArtifact,
  type WorkflowRunDetail,
} from '../api/client';
import { loadProjectFamilies } from '../lib/artifactFamilies';
import { runDeliverableRows, workflowOutputs } from '../lib/deliverables';
import { DeliverableList } from './DeliverableList';
import { ErrorNotice, LoadingState, errorState, type ErrorState } from './Feedback';

export function RunDeliverables({
  run,
  artifacts,
}: {
  run: WorkflowRunDetail;
  artifacts: WorkflowRunArtifact[];
}) {
  const [workflow, setWorkflow] = useState<WorkflowDetail | null>(null);
  const [projectArtifacts, setProjectArtifacts] = useState<ArtifactFamily[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<ErrorState | null>(null);
  const [reloadToken, setReloadToken] = useState(0);
  const projectId = run.projectId ?? '';
  const artifactSignature = artifacts
    .map(
      (artifact) =>
        `${artifact.stepId}:${artifact.attempt}:${artifact.artifactId}`,
    )
    .join('|');

  useEffect(() => {
    let active = true;
    setLoading(true);
    setError(null);
    Promise.all([
      api.getWorkflow(run.workflowId, run.workflowVersion),
      projectId
        ? loadProjectFamilies(projectId)
        : Promise.resolve<ArtifactFamily[]>([]),
    ])
      .then(([detail, families]) => {
        if (!active) {
          return;
        }
        setWorkflow(detail);
        setProjectArtifacts(families);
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
  }, [
    projectId,
    run.runId,
    run.workflowId,
    run.workflowVersion,
    artifactSignature,
    reloadToken,
  ]);

  return (
    <section className="card" aria-labelledby="run-deliverables">
      <h2 id="run-deliverables" tabIndex={-1}>
        Deliverables
      </h2>
      <p className="muted small">
        Declared outputs of {run.workflowId}@{run.workflowVersion} and the
        artifact versions this run produced for them.
      </p>
      {loading && workflow === null && error === null && (
        <LoadingState label="Loading deliverables…" />
      )}
      {error !== null && <ErrorNotice error={error} />}
      {workflow !== null && (
        <>
          {workflowOutputs(workflow).length === 0 ? (
            <p className="muted small">
              This workflow declares no final deliverables.
            </p>
          ) : (
            <DeliverableList
              projectId={projectId}
              rows={runDeliverableRows(
                workflow,
                run.runId,
                artifacts,
                projectArtifacts,
              )}
            />
          )}
        </>
      )}
    </section>
  );
}
