import { useEffect, useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { api, type WorkflowRunSummary } from '../api/client';
import {
  EmptyState,
  ErrorNotice,
  LoadingState,
  errorState,
  type ErrorState,
} from '../components/Feedback';
import { PageHeader } from '../components/PageHeader';
import { StatusBadge } from '../components/StatusBadge';
import { when } from '../lib/format';

export function RunsPage() {
  const [search] = useSearchParams();
  const workflow = search.get('workflow');
  const [workflowId, workflowVersion] = workflow?.split('@') ?? [];
  const [runs, setRuns] = useState<WorkflowRunSummary[]>([]);
  const [error, setError] = useState<ErrorState | null>(null);
  const [loading, setLoading] = useState(true);

  const load = async () => {
    setLoading(true);
    setError(null);
    try {
      setRuns(await api.listRuns(50, 0, workflowId, workflowVersion));
    } catch (cause) {
      setError(errorState(cause, () => void load()));
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    void load();
  }, [workflow]);

  return (
    <section className="page">
      <PageHeader
        title="Runs"
        description={
          workflow
            ? `Recent runs for ${workflow}.`
            : 'Recent workflow runs on this host.'
        }
      />

      {error !== null && <ErrorNotice error={error} />}

      {loading && runs.length === 0 ? (
        <LoadingState label="Loading runs…" />
      ) : runs.length === 0 ? (
        error === null && (
          <EmptyState>
            No runs yet. Start one from the workflow catalog.
          </EmptyState>
        )
      ) : (
        <div className="table-wrap">
          <table className="table">
            <thead>
              <tr>
                <th>Status</th>
                <th>Workflow</th>
                <th>Run</th>
                <th>Updated</th>
              </tr>
            </thead>
            <tbody>
              {runs.map((run) => (
                <tr key={run.runId}>
                  <td>
                    <StatusBadge status={run.status} />
                  </td>
                  <td>
                    {run.workflowId}@{run.workflowVersion}
                  </td>
                  <td>
                    <Link to={`/runs/${run.runId}`}>{run.runId}</Link>
                  </td>
                  <td className="muted">{when(run.updatedAt)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}
