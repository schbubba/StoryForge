import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { api, type WorkflowRunSummary } from '../api/client';
import { StatusBadge } from '../components/StatusBadge';
import { errorMessage, when } from '../lib/format';

export function RunsPage() {
  const [runs, setRuns] = useState<WorkflowRunSummary[]>([]);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    api
      .listRuns()
      .then(setRuns)
      .catch((cause) => setError(errorMessage(cause)));
  }, []);

  return (
    <section className="page">
      <header className="page-header">
        <div>
          <h1>Runs</h1>
          <p className="muted">Recent workflow runs on this host.</p>
        </div>
      </header>

      {error && <p className="error" role="alert">{error}</p>}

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
          {runs.length === 0 && (
            <tr>
              <td colSpan={4} className="muted">
                No runs yet. Start one from the workflow catalog.
              </td>
            </tr>
          )}
        </tbody>
      </table>
    </section>
  );
}
