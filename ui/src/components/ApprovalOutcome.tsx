import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { api, type WorkflowDetail, type WorkflowRunDetail } from '../api/client';
import type { ApprovalItem } from '../lib/approvals';
import { nextStepNames } from '../lib/approvalContent';
import { BusyButton, ErrorNotice, type ErrorState } from './Feedback';
import { StatusBadge } from './StatusBadge';

export type DecisionChoice = 'approved' | 'rejected';

export interface ApprovedDecision {
  item: ApprovalItem;
  run: WorkflowRunDetail;
  decision: DecisionChoice;
  workflow: WorkflowDetail | null;
}

export interface ClosedApproval {
  item: ApprovalItem;
  run: WorkflowRunDetail | null;
  error: ErrorState;
  note: string;
  decision: DecisionChoice | '';
}

export type ApprovalOutcome =
  | ({ kind: 'decision' } & ApprovedDecision)
  | ({ kind: 'closed' } & ClosedApproval);

interface ApprovalOutcomeCardProps {
  outcome: ApprovalOutcome;
  onDismiss: () => void;
}

export function ApprovalOutcomeCard({
  outcome,
  onDismiss,
}: ApprovalOutcomeCardProps) {
  const [workflow, setWorkflow] = useState<WorkflowDetail | null>(
    outcome.kind === 'decision' ? outcome.workflow : null,
  );
  const [nextLoading, setNextLoading] = useState(
    outcome.kind === 'decision' &&
      outcome.decision === 'approved' &&
      outcome.workflow === null,
  );

  useEffect(() => {
    if (
      outcome.kind !== 'decision' ||
      outcome.decision !== 'approved' ||
      workflow !== null
    ) {
      setNextLoading(false);
      return undefined;
    }
    let active = true;
    setNextLoading(true);
    api
      .getWorkflow(outcome.run.workflowId, outcome.run.workflowVersion)
      .then((next) => {
        if (active) {
          setWorkflow(next);
          setNextLoading(false);
        }
      })
      .catch(() => {
        if (active) {
          setNextLoading(false);
        }
      });
    return () => {
      active = false;
    };
  }, [outcome, workflow]);

  if (outcome.kind === 'decision') {
    const nextSteps = nextStepNames(
      workflow,
      outcome.item.approval.stepId,
      outcome.decision,
    );
    const nextText =
      outcome.decision === 'rejected'
        ? 'None. The run was cancelled.'
        : nextLoading
          ? 'Loading next step…'
          : nextSteps.length > 0
            ? nextSteps.join(', ')
            : workflow
              ? 'No later step is listed.'
              : 'Open the run to follow the next step.';

    return (
      <section
        className="card approval-outcome"
        aria-label="Decision result"
        aria-live="polite"
      >
        <h2>Decision recorded</h2>
        <p>
          {outcome.decision === 'approved'
            ? 'You approved this step. The run can continue.'
            : 'You rejected this step. The run was cancelled.'}
        </p>
        <dl className="facts">
          <dt>Project</dt>
          <dd>
            <Link
              to={`/projects/${encodeURIComponent(
                outcome.item.project.projectId,
              )}`}
            >
              {outcome.item.project.name}
            </Link>
          </dd>
          <dt>Run</dt>
          <dd>
            <Link to={`/runs/${encodeURIComponent(outcome.run.runId)}`}>
              {outcome.run.runId}
            </Link>
          </dd>
          <dt>Run state</dt>
          <dd>
            <StatusBadge status={outcome.run.status} />
          </dd>
          <dt>Next step</dt>
          <dd>{nextText}</dd>
        </dl>
        <div className="actions">
          <BusyButton onClick={onDismiss}>
            Back to pending approvals
          </BusyButton>
          <Link to={`/runs/${encodeURIComponent(outcome.run.runId)}`}>
            Open run
          </Link>
        </div>
      </section>
    );
  }

  const choiceLabel =
    outcome.decision === 'approved'
      ? 'Approve'
      : outcome.decision === 'rejected'
        ? 'Reject'
        : null;

  return (
    <section
      className="card approval-outcome"
      aria-label="Approval closed"
      aria-live="polite"
    >
      <h2>Approval no longer waiting</h2>
      <p>
        This approval was closed or already decided. It was removed from the
        pending queue and the decision was not submitted.
      </p>
      <ErrorNotice title="Decision not recorded" error={outcome.error} />
      {choiceLabel !== null && (
        <p className="muted small">
          Your draft choice ({choiceLabel}) was kept locally and not
          submitted.
        </p>
      )}
      {outcome.note.trim() && (
        <p className="approval-kept-note">
          Draft note: <span>{outcome.note}</span>
        </p>
      )}
      <dl className="facts">
        <dt>Project</dt>
        <dd>
          <Link
            to={`/projects/${encodeURIComponent(
              outcome.item.project.projectId,
            )}`}
          >
            {outcome.item.project.name}
          </Link>
        </dd>
        <dt>Run</dt>
        <dd>
          <Link
            to={`/runs/${encodeURIComponent(outcome.item.run.runId)}`}
          >
            {outcome.item.run.runId}
          </Link>
        </dd>
        <dt>Run state</dt>
        <dd>
          {outcome.run ? (
            <StatusBadge status={outcome.run.status} />
          ) : (
            'This run could not be loaded.'
          )}
        </dd>
      </dl>
      <div className="actions">
        <BusyButton onClick={onDismiss}>
          Back to pending approvals
        </BusyButton>
        {outcome.run && (
          <Link to={`/runs/${encodeURIComponent(outcome.run.runId)}`}>
            Open run
          </Link>
        )}
      </div>
    </section>
  );
}
