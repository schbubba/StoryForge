import { useEffect, useRef, useState, type FormEvent } from 'react';
import { api, type ArtifactRevision } from '../api/client';
import { when } from '../lib/format';
import { useSessionPermissions } from '../lib/sessionPermissions';
import {
  canUsePermission,
  permissionMessage,
  reviewFailure,
  revisionStatusLabel,
  type ReviewFailure,
} from '../lib/reviewErrors';
import { ConfirmDialog } from './ConfirmDialog';
import {
  BusyButton,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  errorState,
  type ErrorState,
} from './Feedback';
import { StatusBadge } from './StatusBadge';

type RevisionAction = 'accept' | 'reject' | 'rollback';

interface ArtifactRevisionPanelProps {
  projectId: string;
  artifactId: string;
  currentVersion: number;
  onOpenVersion: (version: number) => void;
  onRevisionChanged: () => void;
  onArtifactsChanged?: () => void;
}

export function ArtifactRevisionPanel({
  projectId,
  artifactId,
  currentVersion,
  onOpenVersion,
  onRevisionChanged,
  onArtifactsChanged,
}: ArtifactRevisionPanelProps) {
  const { actor, scopes, permissions } = useSessionPermissions();
  const [revisions, setRevisions] = useState<ArtifactRevision[] | null>(null);
  const [loading, setLoading] = useState(true);
  const [loadError, setLoadError] = useState<ErrorState | null>(null);
  const [reloadToken, setReloadToken] = useState(0);
  const [instruction, setInstruction] = useState('');
  const [requestBusy, setRequestBusy] = useState(false);
  const [requestFailure, setRequestFailure] = useState<ReviewFailure | null>(
    null,
  );
  const [requestSuccess, setRequestSuccess] = useState<string | null>(null);
  const [pendingAction, setPendingAction] = useState<{
    revision: ArtifactRevision;
    action: RevisionAction;
  } | null>(null);
  const [actionBusy, setActionBusy] = useState(false);
  const [actionFailure, setActionFailure] = useState<ReviewFailure | null>(
    null,
  );
  const [actionSuccess, setActionSuccess] = useState<string | null>(null);
  const alive = useRef(true);
  const submittingRequest = useRef(false);
  const submittingAction = useRef(false);
  const canRun = canUsePermission(
    permissions,
    scopes,
    actor,
    'artifact.write',
    'run',
  );
  const canApprove = canUsePermission(
    permissions,
    scopes,
    actor,
    'approval.review',
    'approve',
  );
  const requestPermission = permissionMessage(
    'Requesting a revision',
    'run',
    scopes,
    actor,
    'artifact.write',
    permissions,
  );
  const actionPermission = permissionMessage(
    'Accepting, rejecting or rolling back a revision',
    'approve',
    scopes,
    actor,
    'approval.review',
    permissions,
  );

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  useEffect(() => {
    let active = true;
    setLoading(true);
    setLoadError(null);
    api
      .listProjectRevisions(projectId)
      .then((list) => {
        if (active) {
          setRevisions(
            list.revisions.filter(
              (revision) => revision.artifactId === artifactId,
            ),
          );
        }
      })
      .catch((cause: unknown) => {
        if (active) {
          setLoadError(
            errorState(cause, () =>
              setReloadToken((value) => value + 1),
            ),
          );
        }
      })
      .finally(() => {
        if (active) {
          setLoading(false);
        }
      });
    return () => {
      active = false;
    };
  }, [projectId, artifactId, reloadToken]);

  const requestRevision = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (
      submittingRequest.current ||
      requestBusy ||
      !instruction.trim() ||
      !actor?.trim()
    ) {
      return;
    }
    submittingRequest.current = true;
    setRequestBusy(true);
    setRequestFailure(null);
    setRequestSuccess(null);
    try {
      const created = await api.requestArtifactRevision(
        projectId,
        artifactId,
        currentVersion,
        {
          instruction: instruction.trim(),
          actor: actor.trim(),
        },
      );
      if (!alive.current) {
        return;
      }
      setLoadError(null);
      if (revisions === null || loadError !== null) {
        setReloadToken((value) => value + 1);
      } else {
        setRevisions((current) => [
          created,
          ...(current ?? []).filter(
            (revision) => revision.revisionId !== created.revisionId,
          ),
        ]);
      }
      setInstruction('');
      setRequestSuccess(
        `Revision requested. Version ${created.resultVersion} is ready for review.`,
      );
      onArtifactsChanged?.();
    } catch (cause) {
      if (!alive.current) {
        return;
      }
      setRequestFailure(
        reviewFailure(cause, {
          fallback: 'Revision not requested',
          conflict: 'Revision conflict',
          missing: 'Artifact content missing',
          timeout: 'Revision timed out',
          gateway: 'Revision failed',
        }),
      );
    } finally {
      submittingRequest.current = false;
      if (alive.current) {
        setRequestBusy(false);
      }
    }
  };

  const runAction = async () => {
    if (
      submittingAction.current ||
      actionBusy ||
      !pendingAction ||
      !actor?.trim()
    ) {
      return;
    }
    const { revision, action } = pendingAction;
    submittingAction.current = true;
    setActionBusy(true);
    setActionFailure(null);
    setActionSuccess(null);
    try {
      const updated = await api.decideArtifactRevision(
        revision.revisionId,
        action,
        { actor: actor.trim() },
      );
      if (!alive.current) {
        return;
      }
      setLoadError(null);
      setRevisions((current) =>
        current
          ? current.map((item) =>
              item.revisionId === updated.revisionId ? updated : item,
            )
          : current,
      );
      setPendingAction(null);
      setActionSuccess(
        `Revision ${updated.revisionId} is ${revisionStatusLabel(
          updated.status,
        ).toLowerCase()}.`,
      );
      onRevisionChanged();
    } catch (cause) {
      if (!alive.current) {
        return;
      }
      setPendingAction(null);
      const fallback =
        action === 'accept'
          ? 'Revision not accepted'
          : action === 'reject'
            ? 'Revision not rejected'
            : 'Revision not rolled back';
      setActionFailure(
        reviewFailure(cause, {
          fallback,
          conflict: 'Revision conflict',
          missing: 'Revision not found',
        }),
      );
      setReloadToken((value) => value + 1);
      onRevisionChanged();
    } finally {
      submittingAction.current = false;
      if (alive.current) {
        setActionBusy(false);
      }
    }
  };

  const hasActionable = Boolean(
    revisions?.some(
      (revision) =>
        revision.status === 'requested' ||
        (revision.status === 'accepted' &&
          revision.activeVersion === revision.resultVersion),
    ),
  );

  const dialogTitle =
    pendingAction?.action === 'accept'
      ? 'Accept revision?'
      : pendingAction?.action === 'reject'
        ? 'Reject revision?'
        : 'Roll back revision?';
  const dialogConfirm =
    pendingAction?.action === 'accept'
      ? 'Accept revision'
      : pendingAction?.action === 'reject'
        ? 'Reject revision'
        : 'Roll back revision';
  const dialogBusy =
    pendingAction?.action === 'accept'
      ? 'Accepting…'
      : pendingAction?.action === 'reject'
        ? 'Rejecting…'
        : 'Rolling back…';

  return (
    <section
      className="artifact-review-block"
      aria-labelledby="artifact-revision-heading"
    >
      <h5 id="artifact-revision-heading">Revisions</h5>
      <p className="muted small">
        Requesting or accepting a revision changes the artifact version or its
        review state. It does not release a run.
      </p>
      <p className="muted small">
        Revision requests for this artifact, newest first.
      </p>
      {canRun ? (
        <form
          className="artifact-revision-form"
          onSubmit={(event) => void requestRevision(event)}
          aria-busy={requestBusy}
        >
          {requestFailure !== null && (
            <ErrorNotice
              title={requestFailure.title}
              error={requestFailure.error}
            />
          )}
          {requestSuccess !== null && (
            <p className="notice notice-success" role="status">
              {requestSuccess}
            </p>
          )}
          <label className="field">
            <span>Revision instruction</span>
            <textarea
              rows={3}
              maxLength={2000}
              required
              value={instruction}
              disabled={requestBusy}
              onChange={(event) => setInstruction(event.target.value)}
            />
          </label>
          <p className="muted small">
            Ask for a complete replacement of version {currentVersion}. The
            result is added as a new version for review.
          </p>
          <div className="actions">
            <BusyButton
              type="submit"
              className="primary"
              busy={requestBusy}
              busyLabel="Requesting revision…"
              disabled={!instruction.trim()}
            >
              Request revision
            </BusyButton>
          </div>
        </form>
      ) : (
        <PermissionDenied>{requestPermission}</PermissionDenied>
      )}
      {actionFailure !== null && (
        <ErrorNotice title={actionFailure.title} error={actionFailure.error} />
      )}
      {actionSuccess !== null && (
        <p className="notice notice-success" role="status">
          {actionSuccess}
        </p>
      )}
      {hasActionable && !canApprove && (
        <PermissionDenied>{actionPermission}</PermissionDenied>
      )}
      {loading && revisions === null && loadError === null && (
        <LoadingState label="Loading revisions…" />
      )}
      {loadError !== null && <ErrorNotice error={loadError} />}
      {revisions !== null && revisions.length === 0 && (
        <p className="muted">No revision requests for this artifact yet.</p>
      )}
      {revisions !== null && revisions.length > 0 && (
        <ul className="artifact-revision-list">
          {revisions.map((revision) => (
            <li key={revision.revisionId} className="artifact-revision-item">
              <div className="artifact-revision-head">
                <strong>{revision.revisionId}</strong>{' '}
                <StatusBadge status={revision.status} />
              </div>
              <p>
                Source version {revision.sourceVersion} → result version{' '}
                {revision.resultVersion}{' '}
                {revision.resultVersion !== currentVersion && (
                  <button
                    type="button"
                    className="small"
                    onClick={() => onOpenVersion(revision.resultVersion)}
                  >
                    Open version {revision.resultVersion}
                  </button>
                )}
              </p>
              <p>
                <strong>Instruction:</strong> {revision.instruction}
              </p>
              <p className="muted small">
                Requested by {revision.actor} · {when(revision.createdAt)}
                {revision.decidedAt &&
                  ` · ${revisionStatusLabel(revision.status)} by ${
                    revision.decidedBy ?? 'unknown'
                  } · ${when(revision.decidedAt)}`}
                {revision.activeVersion != null &&
                  ` · Active version ${revision.activeVersion}`}
              </p>
              {canApprove && revision.status === 'requested' && (
                <div className="actions">
                  <BusyButton
                    aria-label={`Accept revision ${revision.revisionId}`}
                    disabled={actionBusy}
                    onClick={() =>
                      setPendingAction({ revision, action: 'accept' })
                    }
                  >
                    Accept
                  </BusyButton>
                  <BusyButton
                    aria-label={`Reject revision ${revision.revisionId}`}
                    disabled={actionBusy}
                    onClick={() =>
                      setPendingAction({ revision, action: 'reject' })
                    }
                  >
                    Reject
                  </BusyButton>
                </div>
              )}
              {canApprove &&
                revision.status === 'accepted' &&
                revision.activeVersion === revision.resultVersion && (
                  <div className="actions">
                    <BusyButton
                      aria-label={`Roll back revision ${revision.revisionId}`}
                      disabled={actionBusy}
                      onClick={() =>
                        setPendingAction({ revision, action: 'rollback' })
                      }
                    >
                      Roll back
                    </BusyButton>
                  </div>
                )}
            </li>
          ))}
        </ul>
      )}
      {pendingAction && (
        <ConfirmDialog
          open
          title={dialogTitle}
          confirmLabel={dialogConfirm}
          busyLabel={dialogBusy}
          danger={pendingAction.action !== 'accept'}
          busy={actionBusy}
          onConfirm={() => void runAction()}
          onCancel={() => {
            if (!actionBusy) {
              setPendingAction(null);
            }
          }}
        >
          {pendingAction.action === 'accept' ? (
            <p>
              Accept revision <code>{pendingAction.revision.revisionId}</code>?
              Result version {pendingAction.revision.resultVersion} becomes the
              active and approved version.
            </p>
          ) : pendingAction.action === 'reject' ? (
            <p>
              Reject revision <code>{pendingAction.revision.revisionId}</code>?
              Result version {pendingAction.revision.resultVersion} is marked
              rejected and the active version does not change.
            </p>
          ) : (
            <p>
              Roll back revision{' '}
              <code>{pendingAction.revision.revisionId}</code>? The prior
              active version is restored and result version{' '}
              {pendingAction.revision.resultVersion} is marked rejected for QA.
            </p>
          )}
          <p className="muted small">
            This does not release a run. Run approval steps stay in Approvals.
          </p>
        </ConfirmDialog>
      )}
    </section>
  );
}
