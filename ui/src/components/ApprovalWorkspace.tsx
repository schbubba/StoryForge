import { forwardRef } from 'react';
import { approvalItemKey, type ApprovalItem } from '../lib/approvals';
import {
  ApprovalOutcomeCard,
  type ApprovalOutcome,
  type ApprovedDecision,
  type ClosedApproval,
} from './ApprovalOutcome';
import { ApprovalReviewPanel } from './ApprovalReviewPanel';

interface ApprovalWorkspaceProps {
  outcome: ApprovalOutcome | null;
  selectedItem: ApprovalItem | null;
  canApprove: boolean;
  scopes: string[] | null;
  permissions?: string[] | null;
  onDismiss: () => void;
  onDecided: (result: ApprovedDecision) => void;
  onClosed: (result: ClosedApproval) => void;
}

export const ApprovalWorkspace = forwardRef<
  HTMLDivElement,
  ApprovalWorkspaceProps
>(function ApprovalWorkspace(
  {
    outcome,
    selectedItem,
    canApprove,
    scopes,
    permissions = null,
    onDismiss,
    onDecided,
    onClosed,
  },
  ref,
) {
  return (
    <div
      ref={ref}
      className="approvals-review-pane"
      role="region"
      aria-label="Approval review workspace"
      tabIndex={-1}
    >
      {outcome !== null && (
        <ApprovalOutcomeCard
          key={`${outcome.kind}:${outcome.item.run.runId}:${outcome.item.approval.stepId}:${
            outcome.kind === 'decision'
              ? outcome.decision
              : outcome.decision || 'closed'
          }`}
          outcome={outcome}
          onDismiss={onDismiss}
        />
      )}

      {outcome === null && selectedItem && (
        <ApprovalReviewPanel
          key={approvalItemKey(selectedItem.approval)}
          item={selectedItem}
          canApprove={canApprove}
          scopes={scopes}
          permissions={permissions}
          onDecided={onDecided}
          onClosed={onClosed}
        />
      )}

      {outcome === null && !selectedItem && (
        <section className="card approval-placeholder">
          <p className="muted">
            Select a pending approval to review its prompt and content.
          </p>
        </section>
      )}
    </div>
  );
});
