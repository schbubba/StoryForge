import { useEffect, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import {
  api,
  isActive,
  type WorkflowRunDetail,
  type WorkflowRunEvent,
} from '../api/client';
import { StatusBadge } from '../components/StatusBadge';
import { errorMessage, oneLine, when } from '../lib/format';

export function RunPage() {
  const { runId } = useParams();
  const [run, setRun] = useState<WorkflowRunDetail | null>(null);
  const [events, setEvents] = useState<WorkflowRunEvent[]>([]);
  const [note, setNote] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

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
          setError(null);
        }
      } catch (cause) {
        if (live) {
          setError(errorMessage(cause));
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

  const decide = async (decision: 'approved' | 'rejected') => {
    if (!runId || !run?.pendingStepId) {
      return;
    }

    setBusy(true);
    setError(null);
    try {
      setRun(
        await api.decide(runId, run.pendingStepId, {
          decision,
          note: note.trim() || undefined,
        }),
      );
      setNote('');
    } catch (cause) {
      setError(errorMessage(cause));
    } finally {
      setBusy(false);
    }
  };

  const cancel = async () => {
    if (!runId) {
      return;
    }

    setBusy(true);
    setError(null);
    try {
      setRun(await api.cancelRun(runId));
    } catch (cause) {
      setError(errorMessage(cause));
    } finally {
      setBusy(false);
    }
  };

  if (!run && !error) {
    return <p className="muted">Loading run…</p>;
  }

  if (!run) {
    return (
      <section className="page">
        <p className="error" role="alert">{error}</p>
        <Link to="/runs">Back to runs</Link>
      </section>
    );
  }

  return (
    <section className="page">
      <header className="page-header">
        <div>
          <h1 className="mono">{run.runId}</h1>
          <p className="muted">
            {run.workflowId}@{run.workflowVersion} · started {when(run.createdAt)}
          </p>
        </div>
        <div className="actions">
          <StatusBadge status={run.status} />
          {isActive(run.status) && (
            <button type="button" className="danger" disabled={busy} onClick={() => void cancel()}>
              Cancel run
            </button>
          )}
        </div>
      </header>

      {error && <p className="error" role="alert">{error}</p>}
      {run.error && <p className="error">{oneLine(run.error)}</p>}

      {run.pendingStepId && (
        <section className="card approval" aria-label="Approval">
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
            <button
              type="button"
              className="primary"
              disabled={busy}
              onClick={() => void decide('approved')}
            >
              Approve
            </button>
            <button
              type="button"
              className="danger"
              disabled={busy}
              onClick={() => void decide('rejected')}
            >
              Reject
            </button>
          </div>
        </section>
      )}

      <section className="card">
        <h2>Steps</h2>
        <p className="muted small">
          Outputs are the names recorded by the run store. Artifact content is
          not served by the app API yet.
        </p>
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
