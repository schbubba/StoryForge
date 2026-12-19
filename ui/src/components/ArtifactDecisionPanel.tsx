import { useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { ApiError, api, type ArtifactDecision } from '../api/client';
import { when } from '../lib/format';
import { useSessionPermissions } from '../lib/sessionPermissions';
import {
  canUsePermission,
  permissionMessage,
  reviewFailure,
  type ReviewFailure,
} from '../lib/reviewErrors';
import { ConfirmDialog } from './ConfirmDialog';
import {
  BusyButton,
  ErrorNotice,
  PermissionDenied,
} from './Feedback';
import { StatusBadge } from './StatusBadge';

interface ArtifactDecisionPanelProps {
  projectId: string;
  artifactId: string;
  version: number;
  decision: ArtifactDecision | null;
  onRecorded: (decision: ArtifactDecision) => void;
  onConflict?: () => void;
}

export function ArtifactDecisionPanel({
  projectId,
  artifactId,
  version,
  decision,
  onRecorded,
  onConflict,
}: ArtifactDecisionPanelProps) {
  const { actor, scopes, permissions } = useSessionPermissions();
  const [choice, setChoice] = useState<'' | 'approved' | 'rejected'>('');
  const [note, setNote] = useState('');
  const [confirmOpen, setConfirmOpen] = useState(false);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<ReviewFailure | null>(null);
  const [success, setSuccess] = useState<string | null>(null);
  const alive = useRef(true);
  const submitting = useRef(false);
  const canApprove = canUsePermission(
    permissions,
    scopes,
    actor,
    'approval.review',
    'approve',
  );
  const permission = permissionMessage(
    'Recording an artifact decision',
    'approve',
    scopes,
    actor,
    'approval.review',
    permissions,
  );
  const choiceLabel =
    choice === 'approved' ? 'Approve' : choice === 'rejected' ? 'Reject' : null;

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  const submit = async () => {
    if (submitting.current || busy || !choice || !actor?.trim()) {
      return;
    }
    submitting.current = true;
    setBusy(true);
    setFailure(null);
    setSuccess(null);
    try {
      const recorded = await api.recordArtifactDecision(
        projectId,
        artifactId,
        version,
        {
          decision: choice,
          comment: note.trim() || undefined,
          actor: actor.trim(),
        },
      );
      if (!alive.current) {
        return;
      }
      setChoice('');
      setNote('');
      setConfirmOpen(false);
      setSuccess(
        recorded.decision === 'approved'
          ? 'Artifact version approved.'
          : 'Artifact version rejected.',
      );
      onRecorded(recorded);
    } catch (cause) {
      if (!alive.current) {
        return;
      }
      setConfirmOpen(false);
      setFailure(
        reviewFailure(cause, {
          fallback: 'Decision not recorded',
          conflict: 'Decision conflict',
          missing: 'Artifact version not found',
        }),
      );
      if (cause instanceof ApiError && cause.status === 409) {
        onConflict?.();
      }
    } finally {
      submitting.current = false;
      if (alive.current) {
        setBusy(false);
      }
    }
  };

  return (
    <section
      className="artifact-review-block"
      aria-labelledby="artifact-decision-heading"
    >
      <h5 id="artifact-decision-heading">Artifact decision</h5>
      <p className="muted small">
        This records the review state for this artifact version. It does not
        release a run; run approval steps are decided in{' '}
        <Link to="/approvals">Approvals</Link>.
      </p>
      {success !== null && (
        <p className="notice notice-success" role="status">
          {success}
        </p>
      )}
      {failure !== null && (
        <ErrorNotice title={failure.title} error={failure.error} />
      )}
      {decision !== null ? (
        <>
          <div className="artifact-decision-current">
            <p>
              <StatusBadge status={decision.decision} /> by{' '}
              <strong>{decision.actor}</strong> · {when(decision.decidedAt)}
            </p>
            <p className="muted small">
              {decision.comment
                ? `Note: ${decision.comment}`
                : 'No note recorded.'}
            </p>
          </div>
          {failure !== null && (choiceLabel !== null || note.trim()) && (
            <div className="artifact-decision-kept">
              <p className="muted small">
                This version already has a decision. Your draft was kept
                locally and not submitted.
              </p>
              {choiceLabel !== null && (
                <p className="muted small">
                  Draft choice: <strong>{choiceLabel}</strong>
                </p>
              )}
              {note.trim() && (
                <p className="approval-kept-note">
                  Draft note: <span>{note.trim()}</span>
                </p>
              )}
            </div>
          )}
        </>
      ) : (
        <>
          <p className="muted small">
            No decision yet. A pending latest version blocks the QA gate.
          </p>
          {canApprove ? (
            <form
              className="artifact-decision-form"
              onSubmit={(event) => {
                event.preventDefault();
                if (choice) {
                  setConfirmOpen(true);
                }
              }}
              aria-busy={busy}
            >
              <fieldset
                className="decision-choices"
                disabled={busy}
                aria-describedby="artifact-decision-help"
              >
                <legend>Choose an artifact decision</legend>
                <label className="decision-choice">
                  <input
                    type="radio"
                    name={`artifact-decision-${artifactId}-${version}`}
                    value="approved"
                    checked={choice === 'approved'}
                    onChange={() => setChoice('approved')}
                  />
                  Approve
                </label>
                <label className="decision-choice">
                  <input
                    type="radio"
                    name={`artifact-decision-${artifactId}-${version}`}
                    value="rejected"
                    checked={choice === 'rejected'}
                    onChange={() => setChoice('rejected')}
                  />
                  Reject
                </label>
              </fieldset>
              <label className="field">
                <span>Decision note (optional)</span>
                <textarea
                  rows={3}
                  maxLength={1000}
                  value={note}
                  disabled={busy}
                  onChange={(event) => setNote(event.target.value)}
                />
              </label>
              <p className="muted small" id="artifact-decision-help">
                Approve marks this version approved for QA. Reject marks it
                rejected. Neither action releases a run.
              </p>
              <div className="actions">
                <BusyButton
                  type="submit"
                  className="primary"
                  disabled={!choice}
                >
                  Record decision
                </BusyButton>
              </div>
            </form>
          ) : (
            <PermissionDenied>{permission}</PermissionDenied>
          )}
        </>
      )}
      <ConfirmDialog
        open={confirmOpen}
        title={
          choice === 'approved'
            ? 'Approve artifact version?'
            : 'Reject artifact version?'
        }
        confirmLabel={
          choice === 'approved' ? 'Approve artifact' : 'Reject artifact'
        }
        busyLabel={choice === 'approved' ? 'Approving…' : 'Rejecting…'}
        danger={choice === 'rejected'}
        busy={busy}
        onConfirm={() => void submit()}
        onCancel={() => {
          if (!busy) {
            setConfirmOpen(false);
          }
        }}
      >
        <p>
          Record {choice === 'approved' ? 'approval' : 'rejection'} for{' '}
          <code>
            {artifactId}@{version}
          </code>
          ?
        </p>
        {note.trim() && <p>Note: {note.trim()}</p>}
        <p className="muted small">
          This records the artifact review state. It does not release a run.
        </p>
      </ConfirmDialog>
    </section>
  );
}
