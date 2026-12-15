import { useEffect, useRef, useState } from 'react';
import { useParams } from 'react-router-dom';
import {
  api,
  isActive,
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
import { StatusBadge } from '../components/StatusBadge';
import { oneLine, when } from '../lib/format';
import { hasScope } from '../api/session';

export function RunPage() {
  const { runId = '' } = useParams();
  return <RunPageContent key={runId} runId={runId} />;
}

function RunPageContent({ runId }: { runId: string }) {
  const [run, setRun] = useState<WorkflowRunDetail | null>(null);
  const [events, setEvents] = useState<WorkflowRunEvent[]>([]);
  const [note, setNote] = useState('');
  const [loadError, setLoadError] = useState<ErrorState | null>(null);
  const [actionError, setActionError] = useState<ErrorState | null>(null);
  const [busy, setBusy] = useState(false);
  const [retrying, setRetrying] = useState(false);
  const [confirmCancel, setConfirmCancel] = useState(false);
  const [scopes, setScopes] = useState<string[] | null>(null);
  const refreshRequest = useRef(0);
  const actionRequest = useRef(0);
  const alive = useRef(true);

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

  const refresh = async () => {
    if (!runId || !alive.current) {
      return;
    }
    const request = ++refreshRequest.current;
    setRetrying(true);
    try {
      const next = await api.getRun(runId);
      if (!alive.current || request !== refreshRequest.current) {
        return;
      }
      setRun(next);
      setLoadError(null);
    } catch (cause) {
      if (alive.current && request === refreshRequest.current) {
        setLoadError(errorState(cause, () => void refresh()));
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

    let live = true;
    const load = async () => {
      try {
        const next = await api.getRun(runId);
        if (live) {
          setRun(next);
          setLoadError(null);
        }
      } catch (cause) {
        if (live) {
          setLoadError(errorState(cause, () => void refresh()));
        }
      }
    };

    void load();
    if (!run || isActive(run.status)) {
      const timer = setInterval(() => void load(), 2000);
      return () => {
        live = false;
        clearInterval(timer);
      };
    }

    return () => {
      live = false;
    };
  }, [runId, run?.status]);

  useEffect(() => {
    setEvents([]);
    if (!runId || typeof EventSource === 'undefined') {
      return;
    }

    const source = new EventSource(`/api/runs/${encodeURIComponent(runId)}/events`);
    source.onmessage = (message) => {
      try {
        const event = JSON.parse(message.data) as WorkflowRunEvent;
        if (typeof event.sequence === 'number') {
          setEvents((current) => {
            if (current.some((item) => item.sequence === event.sequence)) {
              return current;
            }
            return [...current, event]
              .sort((left, right) => left.sequence - right.sequence)
              .slice(-100);
          });
        }
      } catch {
        // The stream can carry a keep-alive frame that is not JSON.
      }
    };
    // Let EventSource reconnect after a transient error; the browser sends
    // Last-Event-ID with the last sequence it saw so the host can resume.
    return () => source.close();
  }, [runId]);

  const canApprove = scopes === null || hasScope(scopes, 'approve');

  const decide = async (decision: 'approved' | 'rejected') => {
    if (!runId || !run?.pendingStepId || !alive.current) {
      return;
    }
    const pendingStepId = run.pendingStepId;
    const request = ++actionRequest.current;

    setBusy(true);
    setActionError(null);
    try {
      const next = await api.decide(runId, pendingStepId, {
        decision,
        note: note.trim() || undefined,
      });
      if (!alive.current || request !== actionRequest.current) {
        return;
      }
      setRun(next);
      setNote('');
    } catch (cause) {
      if (alive.current && request === actionRequest.current) {
        setActionError(errorState(cause));
      }
    } finally {
      if (alive.current && request === actionRequest.current) {
        setBusy(false);
      }
    }
  };

  const cancel = async () => {
    if (!runId || !alive.current) {
      return;
    }
    const request = ++actionRequest.current;

    setBusy(true);
    setActionError(null);
    try {
      const next = await api.cancelRun(runId);
      if (!alive.current || request !== actionRequest.current) {
        return;
      }
      setRun(next);
      setConfirmCancel(false);
    } catch (cause) {
      if (alive.current && request === actionRequest.current) {
        setActionError(errorState(cause));
        setConfirmCancel(false);
      }
    } finally {
      if (alive.current && request === actionRequest.current) {
        setBusy(false);
      }
    }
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
            {run.workflowId}@{run.workflowVersion} · started {when(run.createdAt)}
          </>
        }
        actions={
          <>
            <StatusBadge status={run.status} />
            {isActive(run.status) && (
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
      {run.error && <ErrorNotice message={oneLine(run.error)} />}

      <ConfirmDialog
        open={confirmCancel}
        title="Cancel this run?"
        confirmLabel="Yes, cancel run"
        busyLabel="Cancelling…"
        danger
        busy={busy}
        onConfirm={() => void cancel()}
        onCancel={() => setConfirmCancel(false)}
      >
        The run will stop. Its current step may not finish.
      </ConfirmDialog>

      {run.pendingStepId &&
        (canApprove ? (
          <section className="card approval" aria-label="Approval" aria-busy={busy}>
            <h2>Approval needed</h2>
            <p>
              Step <strong>{run.pendingStepId}</strong> is waiting for a decision.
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

      <section className="card">
        <h2>Steps</h2>
        <p className="muted small">
          Outputs are the names recorded by the run store. Artifact content is
          not served by the app API yet.
        </p>
        <div className="table-wrap">
          <table className="table">
            <thead>
              <tr>
                <th>Step</th>
                <th>Status</th>
                <th>Attempt</th>
                <th>Provider / model</th>
                <th>Outputs</th>
              </tr>
            </thead>
            <tbody>
              {run.steps.map((step) => (
                <tr key={`${step.stepId}-${step.attempt}`} id={`step-${step.stepId}`}>
                  <td className="mono">{step.stepId}</td>
                  <td>
                    <StatusBadge status={step.status} />
                  </td>
                  <td>{step.attempt}</td>
                  <td className="muted">
                    {step.provider ?? '—'}
                    {step.model ? ` / ${step.model}` : ''}
                  </td>
                  <td>
                    {step.outputs.length === 0 ? (
                      <span className="muted">—</span>
                    ) : (
                      <span className="outputs">
                        {step.outputs.map((output) => (
                          <span className="tag" key={output}>
                            {output}
                          </span>
                        ))}
                      </span>
                    )}
                    {step.diagnostics.length > 0 && (
                      <ul className="diagnostics">
                        {step.diagnostics.map((diagnostic) => (
                          <li key={diagnostic}>{oneLine(diagnostic)}</li>
                        ))}
                      </ul>
                    )}
                  </td>
                </tr>
              ))}
              {run.steps.length === 0 && (
                <tr>
                  <td colSpan={5} className="muted">
                    No steps have run yet.
                  </td>
                </tr>
              )}
            </tbody>
          </table>
        </div>
      </section>

      {run.approvals.length > 0 && (
        <section className="card">
          <h2>Decisions</h2>
          <ul className="timeline">
            {run.approvals.map((approval) => (
              <li key={`${approval.stepId}-${approval.decidedAt}`}>
                <StatusBadge status={approval.decision} />
                <strong> {approval.stepId}</strong> by {approval.actor} ·{' '}
                <span className="muted">{when(approval.decidedAt)}</span>
                {approval.note && <p>{approval.note}</p>}
              </li>
            ))}
          </ul>
        </section>
      )}

      {events.length > 0 && (
        <section className="card">
          <h2>Events</h2>
          <ul className="events">
            {events.map((event) => (
              <li key={event.sequence}>
                <span className="muted">{when(event.createdAt)}</span>{' '}
                <code>{event.type}</code>
              </li>
            ))}
          </ul>
        </section>
      )}
    </section>
  );
}
