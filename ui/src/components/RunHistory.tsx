import type {
  WorkflowRunArtifact,
  WorkflowRunAttempt,
} from '../api/client';
import {
  severityLabel,
  severityTone,
  visibleStructuredDiagnostics,
} from '../lib/diagnostics';
import { formatBytes, oneLine, when } from '../lib/format';
import { durationText } from '../lib/runs';
import { StatusBadge } from './StatusBadge';

interface RunHistoryProps {
  attempts: WorkflowRunAttempt[];
  artifacts: WorkflowRunArtifact[];
}

export function RunHistory({ attempts, artifacts }: RunHistoryProps) {
  return (
    <section className="card" aria-labelledby="run-history">
      <h2 id="run-history" tabIndex={-1}>
        Steps and attempts
      </h2>
      <p className="muted small">
        Each row is one recorded attempt. Diagnostics and runtime names are
        history details, not workflow outputs.
      </p>
      <div
        className="table-wrap"
        role="region"
        aria-label="Step attempts table"
        tabIndex={0}
      >
        <table className="table">
          <thead>
            <tr>
              <th>Step</th>
              <th>Attempt</th>
              <th>Status</th>
              <th>Timing</th>
              <th>Runtime</th>
              <th>Outputs</th>
              <th>Details</th>
            </tr>
          </thead>
          <tbody>
            {attempts.map((step) => (
              <tr
                key={`${step.stepId}-${step.attempt}`}
                id={`step-${step.stepId}-${step.attempt}`}
              >
                <td className="mono">{step.stepId}</td>
                <td>{step.attempt}</td>
                <td>
                  <StatusBadge status={step.status} />
                </td>
                <td>
                  <span className="timing">
                    Started {step.startedAt ? when(step.startedAt) : 'not recorded'}
                    <br />
                    Finished {step.finishedAt ? when(step.finishedAt) : 'not recorded'}
                    <br />
                    <span className="muted">
                      Duration {durationText(step.startedAt, step.finishedAt)}
                    </span>
                  </span>
                </td>
                <td className="muted">
                  {step.provider ?? '—'}
                  {step.model ? ` / ${step.model}` : ''}
                </td>
                <td>
                  {step.outputs.length === 0 ? (
                    <span className="muted">—</span>
                  ) : (
                    <span className="outputs">
                      {step.outputs.map((output, index) => (
                        <span className="tag" key={`${index}-${output}`}>
                          {output}
                        </span>
                      ))}
                    </span>
                  )}
                </td>
                <td>
                  {(() => {
                    const structured = visibleStructuredDiagnostics(
                      step.diagnosticEvents,
                    );
                    if (structured.length > 0) {
                      return (
                        <ul
                          className="diagnostics structured-diagnostics"
                          aria-label={`Diagnostics for ${step.stepId} attempt ${step.attempt}`}
                        >
                          {structured.map((event, index) => (
                            <li
                              key={
                                event.occurrenceId ??
                                `${index}-${event.code ?? 'diagnostic'}`
                              }
                            >
                              <span
                                className={`diagnostic-severity severity-${severityTone(
                                  event.severity,
                                )}`}
                              >
                                {severityLabel(event.severity)}
                              </span>{' '}
                              {event.code && <code>{event.code}</code>}{' '}
                              {event.message && (
                                <span>{oneLine(event.message)}</span>
                              )}
                              {event.retryable === true && (
                                <span className="muted"> (retryable)</span>
                              )}
                            </li>
                          ))}
                        </ul>
                      );
                    }
                    if (step.diagnostics.length > 0) {
                      return (
                        <ul className="diagnostics">
                          {step.diagnostics.map((diagnostic, index) => (
                            <li key={`${index}-${diagnostic}`}>
                              {oneLine(diagnostic)}
                            </li>
                          ))}
                        </ul>
                      );
                    }
                    return null;
                  })()}
                  {step.requestId && (
                    <p className="muted small">
                      Request ID: <code>{step.requestId}</code>
                    </p>
                  )}
                  {visibleStructuredDiagnostics(step.diagnosticEvents).length ===
                    0 &&
                    step.diagnostics.length === 0 &&
                    !step.requestId && (
                      <span className="muted">—</span>
                    )}
                </td>
              </tr>
            ))}
            {attempts.length === 0 && (
              <tr>
                <td colSpan={7} className="muted">
                  No steps have run yet.
                </td>
              </tr>
            )}
          </tbody>
        </table>
      </div>

      <h3>Step output references</h3>
      {artifacts.length === 0 ? (
        <p className="muted small">No step output artifacts are recorded yet.</p>
      ) : (
        <div
          className="table-wrap"
          role="region"
          aria-label="Step output references table"
          tabIndex={0}
        >
          <table className="table">
            <thead>
              <tr>
                <th>Step</th>
                <th>Attempt</th>
                <th>Artifact</th>
                <th>Media type</th>
                <th>Size</th>
                <th>Created</th>
                <th>Outputs</th>
              </tr>
            </thead>
            <tbody>
              {artifacts.map((artifact) => (
                <tr key={`${artifact.artifactId}-${artifact.stepId}-${artifact.attempt}`}>
                  <td className="mono">{artifact.stepId}</td>
                  <td>{artifact.attempt}</td>
                  <td>
                    <code>{artifact.artifactId}</code>
                  </td>
                  <td className="muted">{artifact.mediaType}</td>
                  <td className="muted">{formatBytes(artifact.byteLength)}</td>
                  <td className="muted">{when(artifact.createdAt)}</td>
                  <td>
                    {artifact.outputs.length === 0 ? (
                      <span className="muted">—</span>
                    ) : (
                      <span className="outputs">
                        {artifact.outputs.map((output, index) => (
                          <span className="tag" key={`${index}-${output}`}>
                            {output}
                          </span>
                        ))}
                      </span>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}
