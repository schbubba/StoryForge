import { Link } from 'react-router-dom';
import { isActive, type WorkflowRunSummary } from '../api/client';
import { oneLine, when } from '../lib/format';
import { StatusBadge } from './StatusBadge';

interface RunsTableProps {
  runs: WorkflowRunSummary[];
}

export function RunsTable({ runs }: RunsTableProps) {
  return (
    <div
      className="table-wrap"
      role="region"
      aria-label="Runs table"
      tabIndex={0}
    >
      <table className="table">
        <thead>
          <tr>
            <th>Status</th>
            <th>Workflow</th>
            <th>Project</th>
            <th>Run</th>
            <th>Error</th>
            <th>Updated</th>
          </tr>
        </thead>
        <tbody>
          {runs.map((run) => (
            <tr
              key={run.runId}
              className={isActive(run.status) ? 'run-row active' : 'run-row'}
            >
              <td>
                <StatusBadge status={run.status} />
                {isActive(run.status) && (
                  <span className="tag active-tag">Active</span>
                )}
              </td>
              <td>
                {run.workflowId}@{run.workflowVersion}
              </td>
              <td>
                {run.projectId ? (
                  <Link to={`/projects/${encodeURIComponent(run.projectId)}`}>
                    {run.projectId}
                  </Link>
                ) : (
                  <span className="muted">—</span>
                )}
              </td>
              <td>
                <Link to={`/runs/${encodeURIComponent(run.runId)}`}>
                  {run.runId}
                </Link>
              </td>
              <td className="muted">{run.error ? oneLine(run.error) : '—'}</td>
              <td className="muted">{when(run.updatedAt)}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
