import { Link } from 'react-router-dom';
import { isActive, type WorkflowRunDetail } from '../api/client';
import { when } from '../lib/format';
import { StatusBadge } from './StatusBadge';

export function RunSummaryCard({ run }: { run: WorkflowRunDetail }) {
  return (
    <section className="card" aria-labelledby="run-summary">
      <h2 id="run-summary" tabIndex={-1}>
        Run details
      </h2>
      <dl className="facts">
        <dt>Status</dt>
        <dd>
          <StatusBadge status={run.status} />
          {isActive(run.status) && <span className="tag active-tag">Active</span>}
        </dd>
        <dt>Workflow</dt>
        <dd>
          {run.workflowId}@{run.workflowVersion}
        </dd>
        <dt>Project</dt>
        <dd>
          {run.projectId ? (
            <Link to={`/projects/${encodeURIComponent(run.projectId)}`}>
              {run.projectId}
            </Link>
          ) : (
            '—'
          )}
        </dd>
        <dt>Started</dt>
        <dd>{when(run.createdAt)}</dd>
        <dt>Last changed</dt>
        <dd>{when(run.updatedAt)}</dd>
        <dt>Runtime</dt>
        <dd>
          {run.provider ?? '—'}
          {run.model ? ` / ${run.model}` : ''}
        </dd>
        {run.packageHash && (
          <>
            <dt>Package hash</dt>
            <dd>
              <code>{run.packageHash}</code>
            </dd>
          </>
        )}
      </dl>
    </section>
  );
}
