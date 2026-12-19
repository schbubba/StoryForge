import { useEffect, useRef, useState, type FormEvent } from 'react';
import { Link } from 'react-router-dom';
import { ApiError, api } from '../api/client';
import { approvalId, type ApprovalItem } from '../lib/approvals';
import { permissionRequiredText } from '../lib/permissions';
import { useSessionPermissions } from '../lib/sessionPermissions';
import {
  loadApprovalReview,
  type ApprovalReviewData,
} from '../lib/approvalContent';
import type {
  ApprovedDecision,
  ClosedApproval,
  DecisionChoice,
} from './ApprovalOutcome';
import {
  BusyButton,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  errorState,
  type ErrorState,
} from './Feedback';

interface ApprovalReviewPanelProps {
  item: ApprovalItem;
  onDecided: (result: ApprovedDecision) => void;
  onClosed: (result: ClosedApproval) => void;
}

export function ApprovalReviewPanel({
  item,
  onDecided,
  onClosed,
}: ApprovalReviewPanelProps) {
  const { scopes, permissions, can } = useSessionPermissions();
  const canApprove = scopes === null || can('approval.review', 'approve');
  const { approval, project, run } = item;
  const [review, setReview] = useState<ApprovalReviewData | null>(null);
  const [contentLoading, setContentLoading] = useState(true);
  const [contentError, setContentError] = useState<ErrorState | null>(null);
  const [reloadContent, setReloadContent] = useState(0);
  const [choice, setChoice] = useState<DecisionChoice | ''>('');
  const [note, setNote] = useState('');
  const [actionError, setActionError] = useState<ErrorState | null>(null);
  const [busy, setBusy] = useState(false);
  const alive = useRef(true);
  const actionRequest = useRef(0);
  const submitting = useRef(false);

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
      actionRequest.current += 1;
    };
  }, []);

  useEffect(() => {
    let active = true;
    setContentLoading(true);
    setContentError(null);
    loadApprovalReview(item)
      .then((data) => {
        if (!active) {
          return;
        }
        setReview(data);
        if (data.error) {
          setContentError(
            errorState(data.error, () => setReloadContent((value) => value + 1)),
          );
        }
      })
      .catch((cause: unknown) => {
        if (active) {
          setContentError(
            errorState(cause, () => setReloadContent((value) => value + 1)),
          );
        }
      })
      .finally(() => {
        if (active) {
          setContentLoading(false);
        }
      });
    return () => {
      active = false;
    };
  }, [item, reloadContent]);

  const submit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (submitting.current || busy) {
      return;
    }
    if (!choice) {
      return;
    }
    submitting.current = true;
    const request = ++actionRequest.current;
    setBusy(true);
    setActionError(null);
    const decision = choice;
    try {
      const nextRun = await api.decide(run.runId, approval.stepId, {
        decision,
        note: note.trim() || undefined,
      });
      if (!alive.current || request !== actionRequest.current) {
        return;
      }
      onDecided({
        item,
        run: nextRun,
        decision,
        workflow: review?.workflow ?? null,
      });
    } catch (cause) {
      if (!alive.current || request !== actionRequest.current) {
        return;
      }
      const failure = errorState(cause);
      setActionError(failure);
      try {
        const refreshed = await api.getRun(run.runId);
        if (!alive.current || request !== actionRequest.current) {
          return;
        }
        if (
          refreshed.status !== 'waiting_for_approval' ||
          refreshed.pendingStepId !== approval.stepId
        ) {
          onClosed({
            item,
            run: refreshed,
            error: failure,
            note,
            decision,
          });
          return;
        }
      } catch (refreshCause) {
        if (!alive.current || request !== actionRequest.current) {
          return;
        }
        const missing =
          (refreshCause instanceof ApiError && refreshCause.status === 404) ||
          (cause instanceof ApiError && cause.status === 404);
        if (missing) {
          onClosed({
            item,
            run: null,
            error: failure,
            note,
            decision,
          });
          return;
        }
      }
    } finally {
      submitting.current = false;
      if (alive.current && request === actionRequest.current) {
        setBusy(false);
      }
    }
  };

  const stepId = approval.stepId;
  const runHref = `/runs/${encodeURIComponent(run.runId)}#step-${encodeURIComponent(stepId)}`;
  const content = review?.inputs ?? [];

  return (
    <section
      className="card approval-review"
      aria-label="Review approval"
      aria-busy={busy || contentLoading}
    >
      <header className="approval-review-header">
        <div>
          <p className="breadcrumb">
            <Link to={`/projects/${encodeURIComponent(project.projectId)}`}>
              {project.name}
            </Link>
          </p>
          <h2>Review approval</h2>
          <p className="muted small">
            Run <Link to={runHref}>{run.runId}</Link> · step{' '}
            <code>{stepId}</code> · {run.workflowId}@{run.workflowVersion}
          </p>
        </div>
        <Link to={runHref}>Open run</Link>
      </header>

      <section className="approval-prompt" aria-labelledby="approval-prompt-heading">
        <h3 id="approval-prompt-heading">Approval prompt</h3>
        <p>{run.pendingPrompt ?? 'This step is waiting for a decision.'}</p>
      </section>

      <div className="approval-review-grid">
        <section aria-labelledby="approval-content-heading">
          <h3 id="approval-content-heading">Approval content</h3>
          {contentError !== null && (
            <ErrorNotice
              title="Some approval content could not be loaded"
              error={contentError}
              retryBusy={contentLoading}
              retryBusyLabel="Loading content…"
            />
          )}
          {contentLoading && content.length === 0 && (
            <LoadingState label="Loading approval content…" />
          )}
          {!contentLoading && content.length === 0 && (
            <p className="muted">No content inputs are listed for this approval.</p>
          )}
          {content.map((input) => (
            <section
              key={input.name}
              className="approval-content-block"
              aria-label={input.label}
            >
              <h4>{input.label}</h4>
              {input.status === 'ready' ? (
                <pre className="approval-content-text">
                  {input.text && input.text.trim()
                    ? input.text
                    : 'No content was produced for this input.'}
                </pre>
              ) : input.status === 'error' ? (
                <ErrorNotice
                  message={input.message}
                  requestId={input.requestId}
                  onRetry={() => setReloadContent((value) => value + 1)}
                  retryBusy={contentLoading}
                  retryBusyLabel="Loading content…"
                />
              ) : (
                <p className="muted">{input.message}</p>
              )}
            </section>
          ))}
        </section>

        <section
          className="approval-decision"
          aria-labelledby="approval-decision-heading"
        >
          <h3 id="approval-decision-heading">Decision</h3>
          {!canApprove ? (
            <PermissionDenied>
              {permissionRequiredText(
                'Approving or rejecting',
                'approval.review',
                permissions,
              ) ??
                `Approving or rejecting needs the approve scope. This session has: ${
                  scopes?.join(', ') ?? 'unknown scopes'
                }.`}
            </PermissionDenied>
          ) : (
            <form onSubmit={(event) => void submit(event)} aria-busy={busy}>
              {actionError !== null && <ErrorNotice error={actionError} />}
              <fieldset
                className="decision-choices"
                disabled={busy}
                aria-describedby="decision-help"
              >
                <legend>Choose a decision</legend>
                <label className="decision-choice">
                  <input
                    type="radio"
                    name={`decision-${approvalId(approval.runId, approval.stepId)}`}
                    value="approved"
                    checked={choice === 'approved'}
                    onChange={() => setChoice('approved')}
                  />
                  Approve
                </label>
                <label className="decision-choice">
                  <input
                    type="radio"
                    name={`decision-${approvalId(approval.runId, approval.stepId)}`}
                    value="rejected"
                    checked={choice === 'rejected'}
                    onChange={() => setChoice('rejected')}
                  />
                  Reject
                </label>
              </fieldset>
              <label className="field">
                <span>Note (optional)</span>
                <textarea
                  rows={3}
                  value={note}
                  disabled={busy}
                  onChange={(event) => setNote(event.target.value)}
                />
              </label>
              <p className="muted small" id="decision-help">
                Approve lets the run continue. Reject cancels the run.
              </p>
              <div className="actions">
                <BusyButton
                  type="submit"
                  className="primary"
                  busy={busy}
                  busyLabel="Submitting…"
                  disabled={!choice}
                >
                  Submit decision
                </BusyButton>
              </div>
            </form>
          )}
        </section>
      </div>
    </section>
  );
}
