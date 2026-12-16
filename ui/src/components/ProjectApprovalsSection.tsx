import { Link } from 'react-router-dom';
import type { ProjectApproval, ProjectDetail } from '../api/client';
import { EmptyState } from './Feedback';

function Age(seconds: number) {
  if (seconds < 60) {
    return `${seconds} s`;
  }
  if (seconds < 3600) {
    return `${Math.floor(seconds / 60)} min`;
  }
  if (seconds < 86400) {
    return `${Math.floor(seconds / 3600)} h`;
  }
  return `${Math.floor(seconds / 86400)} d`;
}

interface ProjectApprovalsSectionProps {
  project: ProjectDetail;
  approvals: ProjectApproval[];
}

export function ProjectApprovalsSection({
  project,
  approvals,
}: ProjectApprovalsSectionProps) {
  return (
    <section className="card project-section" aria-labelledby="project-approvals">
      <h2 id="project-approvals" tabIndex={-1}>
        Approvals
      </h2>
      <p className="muted small">
        <Link to="/approvals">Open the approval inbox</Link> to review
        approvals across projects.
      </p>
      {project.settings &&
        (project.settings.requireApproval !== undefined ||
          project.settings.reviewer) && (
          <p className="muted small">
            Project review preference:{' '}
            {project.settings.requireApproval
              ? 'approval required'
              : 'no approval required'}
            {project.settings.reviewer
              ? ` · reviewer ${project.settings.reviewer}`
              : ''}
            . Package approval steps still apply.
          </p>
        )}
      {approvals.length === 0 ? (
        <EmptyState>No approvals are waiting.</EmptyState>
      ) : (
        <>
          <p className="muted small">
            {approvals.length} pending approval
            {approvals.length === 1 ? '' : 's'}, oldest first.
          </p>
          <ul className="review-queue">
            {approvals.map((approval) => (
              <li key={`${approval.runId}:${approval.stepId}:${approval.attempt}`}>
                <Link to={approval.runLink}>{approval.runId}</Link>
                {' · step '}
                <code>{approval.stepId}</code>
                {' · attempt '}
                {approval.attempt}
                {' · waiting '}
                {Age(approval.ageSeconds)}
                {' · '}
                <Link
                  to={`/approvals?run=${encodeURIComponent(
                    approval.runId,
                  )}&step=${encodeURIComponent(approval.stepId)}`}
                >
                  Review
                </Link>
              </li>
            ))}
          </ul>
        </>
      )}
    </section>
  );
}
