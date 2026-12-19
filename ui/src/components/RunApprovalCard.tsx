import { useState } from 'react';
import { Link } from 'react-router-dom';
import type { WorkflowRunDetail } from '../api/client';
import { permissionRequiredText } from '../lib/permissions';
import { useSessionPermissions } from '../lib/sessionPermissions';
import { BusyButton, PermissionDenied } from './Feedback';

interface RunApprovalCardProps {
  run: WorkflowRunDetail;
  busy: boolean;
  onDecide: (decision: 'approved' | 'rejected', note: string) => Promise<boolean>;
}

export function RunApprovalCard({
  run,
  busy,
  onDecide,
}: RunApprovalCardProps) {
  const { scopes, permissions, can } = useSessionPermissions();
  const canApprove = scopes === null || can('approval.review', 'approve');
  const [note, setNote] = useState('');
  const pendingStepId = run.pendingStepId;
  if (!pendingStepId) {
    return null;
  }

  if (!canApprove) {
    return (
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
    );
  }

  const submit = async (decision: 'approved' | 'rejected') => {
    const accepted = await onDecide(decision, note);
    if (accepted) {
      setNote('');
    }
  };

  return (
    <section className="card approval" aria-labelledby="run-approval" aria-busy={busy}>
      <h2 id="run-approval" tabIndex={-1}>
        Approval needed
      </h2>
      <p>
        Step <strong>{pendingStepId}</strong> is waiting for a decision.{' '}
        <Link
          to={`/approvals?run=${encodeURIComponent(
            run.runId,
          )}&step=${encodeURIComponent(pendingStepId)}`}
        >
          Review in the approval inbox
        </Link>
      </p>
      {run.pendingPrompt && <p>{run.pendingPrompt}</p>}
      {run.pendingInputs && run.pendingInputs.length > 0 && (
        <p className="muted">Covers: {run.pendingInputs.join(', ')}.</p>
      )}
      <label className="field">
        <span>Note (optional)</span>
        <textarea
          rows={2}
          value={note}
          onChange={(event) => setNote(event.target.value)}
        />
      </label>
      <div className="actions">
        <BusyButton
          className="primary"
          busy={busy}
          onClick={() => void submit('approved')}
        >
          Approve
        </BusyButton>
        <BusyButton
          className="danger"
          busy={busy}
          onClick={() => void submit('rejected')}
        >
          Reject
        </BusyButton>
      </div>
    </section>
  );
}
