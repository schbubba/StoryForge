import { useEffect, useRef, useState } from 'react';
import { Link, useLocation, useParams } from 'react-router-dom';
import {
  api,
  isActive,
  type WorkflowRunArtifact,
  type WorkflowRunAttempt,
  type WorkflowRunDetail,
  type WorkflowRunEvent,
} from '../api/client';
import { ConfirmDialog } from '../components/ConfirmDialog';
import {
  BusyButton,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  errorState,
  type ErrorState,
} from '../components/Feedback';
import { PageHeader } from '../components/PageHeader';
import { RunDeliverables } from '../components/RunDeliverables';
import { RunHistory } from '../components/RunHistory';
import { StatusBadge } from '../components/StatusBadge';
import { oneLine, when } from '../lib/format';
import { attemptsFromSteps, eventDetail, recoveryFor } from '../lib/runs';
import { hasScope } from '../api/session';

type StreamState = 'connecting' | 'live' | 'reconnecting' | 'unavailable' | 'ended';

const STREAM_LABELS: Record<StreamState, string> = {
  connecting: 'Connecting…',
  live: 'Live',
  reconnecting: 'Reconnecting…',
  unavailable: 'Polling only',
  ended: 'Run finished',
};

export function RunPage() {
  const { runId = '' } = useParams();
  return <RunPageContent key={runId} runId={runId} />;
}

function RunPageContent({ runId }: { runId: string }) {
  const location = useLocation();
  const hash = location.hash;
  const [run, setRun] = useState<WorkflowRunDetail | null>(null);
  const [attempts, setAttempts] = useState<WorkflowRunAttempt[] | null>(null);
  const [artifacts, setArtifacts] = useState<WorkflowRunArtifact[]>([]);
  const [events, setEvents] = useState<WorkflowRunEvent[]>([]);
  const [streamState, setStreamState] = useState<StreamState>('connecting');
  const [note, setNote] = useState('');
  const [loadError, setLoadError] = useState<ErrorState | null>(null);
  const [historyError, setHistoryError] = useState<ErrorState | null>(null);
  const [actionError, setActionError] = useState<ErrorState | null>(null);
  const [busy, setBusy] = useState(false);
  const [retrying, setRetrying] = useState(false);
  const [confirmCancel, setConfirmCancel] = useState(false);
  const [scopes, setScopes] = useState<string[] | null>(null);
  const refreshRequest = useRef(0);
  const actionRequest = useRef(0);
  const alive = useRef(true);
  const runStatusRef = useRef<string | null>(null);
  runStatusRef.current = run?.status ?? null;

  useEffect(() => {
    alive.current = true;
    api
      .me()
      .then((identity) => {
        if (alive.current) {
          setScopes(Array.isArray(identity.scopes) ? identity.scopes : null);
        }
      })
      .catch(() => {
        // Keep the approval controls when the session cannot be read.
      });
    return () => {
      alive.current = false;
      refreshRequest.current += 1;
      actionRequest.current += 1;
    };
  }, []);

  const load = async (manual = false) => {
    if (!runId || !alive.current) {
      return;
    }
    const request = ++refreshRequest.current;
    if (manual) {
      setRetrying(true);
    }
    try {
      const next = await api.getRun(runId);
      if (!alive.current || request !== refreshRequest.current) {
        return;
      }
      setRun(next);
      setLoadError(null);

      const [stepsResult, artifactsResult] = await Promise.allSettled([
        api.getRunSteps(runId),
        api.getRunArtifacts(runId),
      ]);
      if (!alive.current || request !== refreshRequest.current) {
        return;
      }
      if (stepsResult.status === 'fulfilled') {
        setAttempts(stepsResult.value.steps ?? []);
      }
      if (artifactsResult.status === 'fulfilled') {
        setArtifacts(
          Array.isArray(artifactsResult.value) ? artifactsResult.value : [],
        );
      }
      if (
        stepsResult.status === 'rejected' ||
        artifactsResult.status === 'rejected'
      ) {
        const reason =
          stepsResult.status === 'rejected'
            ? stepsResult.reason
            : artifactsResult.status === 'rejected'
              ? artifactsResult.reason
              : null;
        setHistoryError(errorState(reason, () => void load(true)));
      } else {
        setHistoryError(null);
      }
    } catch (cause) {
      if (alive.current && request === refreshRequest.current) {
        setLoadError(errorState(cause, () => void load(true)));
      }
    } finally {
      if (alive.current && request === refreshRequest.current) {
        setRetrying(false);
      }
    }
  };

  useEffect(() => {
    if (!runId) {
      return;
    }
    void load(false);
    if (!run || isActive(run.status)) {
      const timer = setInterval(() => void load(false), 2000);
      return () => clearInterval(timer);
    }
    return undefined;
  }, [runId, run?.status]);

  useEffect(() => {
    setEvents([]);
    if (!runId || typeof EventSource === 'undefined') {
      setStreamState('unavailable');
      return;
    }

    const source = new EventSource(`/api/runs/${encodeURIComponent(runId)}/events`);
    source.onopen = () => {
      const status = runStatusRef.current;
      if (status !== null && !isActive(status)) {
        setStreamState('ended');
        return;
      }
      setStreamState('live');
    };
    source.onmessage = (message) => {
      try {
        const event = JSON.parse(message.data) as WorkflowRunEvent;
        if (typeof event.sequence === 'number') {
          setEvents((current) => {
            if (current.some((item) => item.sequence === event.sequence)) {
              return current;
            }
            return [...current, event].sort(
              (left, right) => left.sequence - right.sequence,
            );
          });
        }
      } catch {
        // The stream can carry a keep-alive frame that is not JSON.
      }
    };
    // EventSource reconnects with Last-Event-ID; the host resumes after the
    // last sequence. Sequence deduplication keeps the list stable across that
    // reconnect, and the list keeps every received event.
    source.onerror = () => {
      const status = runStatusRef.current;
      if (status !== null && !isActive(status)) {
        setStreamState('ended');
        return;
      }
      setStreamState('reconnecting');
    };
    return () => source.close();
  }, [runId]);

  const canApprove = scopes === null || hasScope(scopes, 'approve');
  const canRun = scopes === null || hasScope(scopes, 'run');
  const history = attempts ?? (run ? attemptsFromSteps(run.steps) : []);
  const recovery = run ? recoveryFor(run, history) : null;

  useEffect(() => {
    if (!hash) {
      return;
    }
    let target: string;
    try {
      target = decodeURIComponent(hash.slice(1));
    } catch {
      return;
    }
    const element = document.getElementById(target);
    if (element && typeof element.scrollIntoView === 'function') {
      element.scrollIntoView({ block: 'center' });
    }
  }, [hash, history.length, run?.runId]);
  const streamDisplay: StreamState =
    run && !isActive(run.status) ? 'ended' : streamState;

  const perform = async (
    action: () => Promise<WorkflowRunDetail>,
    after?: () => void,
  ) => {
    if (!runId || !alive.current) {
      return;
    }
    const request = ++actionRequest.current;
    setBusy(true);
    setActionError(null);
    try {
      const next = await action();
      if (!alive.current || request !== actionRequest.current) {
        return;
      }
      setRun(next);
      setConfirmCancel(false);
      after?.();
      void load(false);
    } catch (cause) {
      if (alive.current && request === actionRequest.current) {
        setActionError(errorState(cause));
        setConfirmCancel(false);
        // A refused state change can mean the run moved on; refresh it.
        void load(false);
      }
    } finally {
      if (alive.current && request === actionRequest.current) {
        setBusy(false);
      }
    }
  };

  const decide = async (decision: 'approved' | 'rejected') => {
    if (!runId || !run?.pendingStepId) {
      return;
    }
    const pendingStepId = run.pendingStepId;
    await perform(
      () =>
        api.decide(runId, pendingStepId, {
          decision,
          note: note.trim() || undefined,
        }),
      () => setNote(''),
    );
  };

  if (!run && loadError === null) {
    return (
      <section className="page">
        <PageHeader title="Run" back={{ to: '/runs', label: 'Runs' }} />
        <LoadingState label="Loading run…" />
      </section>
    );
  }

  if (!run) {
    return (
      <section className="page">
        <PageHeader title="Run not loaded" back={{ to: '/runs', label: 'Runs' }} />
        <ErrorNotice
          error={loadError}
          retryBusy={retrying}
          retryBusyLabel="Retrying…"
        />
      </section>
    );
  }

  return (
    <section className="page">
      <PageHeader
        back={{ to: '/runs', label: 'Runs' }}
        title={<span className="mono">{run.runId}</span>}
        description={
          <>
            {run.workflowId}@{run.workflowVersion} · started {when(run.createdAt)}{' '}
            · last changed {when(run.updatedAt)}
          </>
        }
        actions={
          <>
            <StatusBadge status={run.status} />
            {isActive(run.status) && canRun && (
              <BusyButton
                className="danger"
                busy={busy}
                onClick={() => setConfirmCancel(true)}
              >
                Cancel run
              </BusyButton>
            )}
          </>
        }
      />

      {actionError !== null && <ErrorNotice error={actionError} />}
      {loadError !== null && (
        <ErrorNotice
          error={loadError}
          retryBusy={retrying}
          retryBusyLabel="Retrying…"
        />
      )}
      {run.error && <ErrorNotice title="Run error" message={oneLine(run.error)} />}

      <ConfirmDialog
        open={confirmCancel}
        title="Cancel this run?"
        confirmLabel="Yes, cancel run"
        busyLabel="Cancelling…"
        danger
        busy={busy}
        onConfirm={() => void perform(() => api.cancelRun(runId))}
        onCancel={() => setConfirmCancel(false)}
      >
        The run will stop. Its current step may not finish.
      </ConfirmDialog>

      <section className="card" aria-label="Run details">
        <h2>Run details</h2>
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

      {run.pendingStepId &&
        (canApprove ? (
          <section className="card approval" aria-label="Approval" aria-busy={busy}>
            <h2>Approval needed</h2>
            <p>
              Step <strong>{run.pendingStepId}</strong> is waiting for a decision.{' '}
              <Link
                to={`/approvals?run=${encodeURIComponent(
                  run.runId,
                )}&step=${encodeURIComponent(run.pendingStepId)}`}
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
                onClick={() => void decide('approved')}
              >
                Approve
              </BusyButton>
              <BusyButton
                className="danger"
                busy={busy}
                onClick={() => void decide('rejected')}
              >
                Reject
              </BusyButton>
            </div>
          </section>
        ) : (
          <PermissionDenied>
            Approving or rejecting needs the approve scope. This session has:{' '}
            {scopes?.join(', ') ?? 'unknown scopes'}.
          </PermissionDenied>
        ))}

      {recovery && (
        <section className="card recovery" aria-label="Recovery" aria-busy={busy}>
          <h2>Recovery</h2>
          {!canRun ? (
            <PermissionDenied>
              Recovery actions need the run scope. This session has:{' '}
              {scopes?.join(', ') ?? 'unknown scopes'}.
            </PermissionDenied>
          ) : (
            <>
              {recovery.kind === 'retry-run' && (
                <div className="actions">
                  <BusyButton
                    className="primary"
                    busy={busy}
                    busyLabel="Retrying…"
                    onClick={() => void perform(() => api.retryRun(runId))}
                  >
                    {recovery.label}
                  </BusyButton>
                </div>
              )}
              {recovery.kind === 'retry-step' && (
                <div className="actions">
                  <BusyButton
                    className="primary"
                    busy={busy}
                    busyLabel="Retrying…"
                    onClick={() =>
                      void perform(() => api.retryStep(runId, recovery.stepId))
                    }
                  >
                    {recovery.label}
                  </BusyButton>
                </div>
              )}
              {recovery.kind === 'resume' && (
                <div className="actions">
                  <BusyButton
                    busy={busy}
                    busyLabel="Resuming…"
                    onClick={() => void perform(() => api.resumeRun(runId))}
                  >
                    {recovery.label}
                  </BusyButton>
                </div>
              )}
              <p className="muted small">{recovery.explanation}</p>
            </>
          )}
        </section>
      )}

      <RunDeliverables run={run} artifacts={artifacts} />

      {historyError !== null && (
        <ErrorNotice
          error={historyError}
          retryBusy={retrying}
          retryBusyLabel="Retrying…"
        />
      )}
      <RunHistory attempts={history} artifacts={artifacts} />

      {run.approvals.length > 0 && (
        <section className="card">
          <h2>Decisions</h2>
          <ul className="timeline">
            {run.approvals.map((approval) => (
              <li key={`${approval.stepId}-${approval.decidedAt}-${approval.round}`}>
                <StatusBadge status={approval.decision} />
                <strong> {approval.stepId}</strong> by {approval.actor} ·{' '}
                <span className="muted">{when(approval.decidedAt)}</span>
                {approval.note && <p>{approval.note}</p>}
              </li>
            ))}
          </ul>
        </section>
      )}

      <section className="card" aria-label="Events">
        <h2>Events</h2>
        <p className="muted small" role="status">
          Stream: {STREAM_LABELS[streamDisplay]}
        </p>
        {events.length === 0 ? (
          <p className="muted small">No events recorded yet.</p>
        ) : (
          <ul className="events" aria-live="polite">
            {events.map((event) => {
              const detail = eventDetail(event.payload);
              return (
                <li key={event.sequence}>
                  <span className="muted">{when(event.createdAt)}</span>{' '}
                  <code>{event.type}</code>
                  {detail && (
                    <span className="muted small event-detail"> {detail}</span>
                  )}
                </li>
              );
            })}
          </ul>
        )}
      </section>
    </section>
  );
}
