import { Link } from 'react-router-dom';
import type { WorkflowRunSummary } from '../api/client';
import { when } from '../lib/format';
import { EmptyState } from './Feedback';
import { StatusBadge } from './StatusBadge';

interface ProjectRunsSectionProps {
  projectId: string;
  runs: WorkflowRunSummary[];
}

export function ProjectRunsSection({
  projectId,
  runs,
}: ProjectRunsSectionProps) {
  return (
    <section className="card project-section" aria-labelledby="project-runs">
      <h2 id="project-runs" tabIndex={-1}>
        Runs
      </h2>
      {runs.length === 0 ? (
        <EmptyState>
          No runs in this project yet.{' '}
          <Link to={`/?project=${encodeURIComponent(projectId)}`}>
            Start one from the workflow catalog
          </Link>
          .
        </EmptyState>
      ) : (
        <div
          className="table-wrap"
          role="region"
          aria-label="Project runs table"
          tabIndex={0}
        >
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
