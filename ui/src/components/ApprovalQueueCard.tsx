import { Link } from 'react-router-dom';
import {
  approvalId,
  approvalItemKey,
  type ApprovalItem,
} from '../lib/approvals';
import { when } from '../lib/format';
import { EmptyState } from './Feedback';

interface ApprovalQueueCardProps {
  items: ApprovalItem[];
  selectedId: string | null;
  onSelect: (item: ApprovalItem) => void;
}

export function ApprovalQueueCard({
  items,
  selectedId,
  onSelect,
}: ApprovalQueueCardProps) {
  return (
    <section
      className="card approvals-queue"
      aria-labelledby="pending-approvals-heading"
    >
      <h2 id="pending-approvals-heading">Pending approvals</h2>
      <p className="muted small">
        {items.length} pending approval{items.length === 1 ? '' : 's'},
        oldest first.
      </p>
      {items.length === 0 ? (
        <EmptyState>No approvals are waiting.</EmptyState>
      ) : (
        <ul className="approval-list">
          {items.map((item) => {
            const id = approvalId(item.approval.runId, item.approval.stepId);
            const isSelected = selectedId === id;
            const runHref = `/runs/${encodeURIComponent(
              item.run.runId,
            )}#step-${encodeURIComponent(item.approval.stepId)}`;
            return (
              <li
                key={approvalItemKey(item.approval)}
                className={
                  isSelected
                    ? 'approval-list-item selected'
                    : 'approval-list-item'
                }
              >
                <button
                  type="button"
                  className={
                    isSelected ? 'approval-select selected' : 'approval-select'
                  }
                  aria-pressed={isSelected}
                  onClick={() => onSelect(item)}
                >
                  <span className="approval-item-project">
                    {item.project.name}
                  </span>
                  <span className="approval-item-run">
                    Run <code>{item.run.runId}</code> · step{' '}
                    <code>{item.approval.stepId}</code>
                  </span>
                  <span className="approval-item-prompt">
                    {item.run.pendingPrompt ?? 'Waiting for a decision.'}
                  </span>
                  <span className="muted small">
                    Waiting since {when(item.waitingSince)}
                  </span>
                </button>
                <div className="approval-list-links small">
                  <Link to={runHref}>Open run</Link>
                  <Link
                    to={`/projects/${encodeURIComponent(
                      item.project.projectId,
                    )}`}
                  >
                    Project
                  </Link>
                </div>
              </li>
            );
          })}
        </ul>
      )}
    </section>
  );
}
