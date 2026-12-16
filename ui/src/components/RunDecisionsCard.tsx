import type { WorkflowRunDetail } from '../api/client';
import { when } from '../lib/format';
import { StatusBadge } from './StatusBadge';

export function RunDecisionsCard({
  approvals,
}: {
  approvals: WorkflowRunDetail['approvals'];
}) {
  if (approvals.length === 0) {
    return null;
  }

  return (
    <section className="card" aria-labelledby="run-decisions">
      <h2 id="run-decisions" tabIndex={-1}>
        Decisions
      </h2>
      <ul className="timeline">
        {approvals.map((approval) => (
          <li key={`${approval.stepId}-${approval.decidedAt}-${approval.round}`}>
            <StatusBadge status={approval.decision} />
            <strong> {approval.stepId}</strong> by {approval.actor} ·{' '}
            <span className="muted">{when(approval.decidedAt)}</span>
            {approval.note && <p>{approval.note}</p>}
          </li>
        ))}
      </ul>
    </section>
  );
}
