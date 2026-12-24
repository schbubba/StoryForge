import { Link } from 'react-router-dom';
import type { OperationsFailures } from '../api/operationsApi';
import { EmptyState } from '../components/Feedback';
import { formatDateTime } from './operations/shared';
import { ruleLabel } from './rulesFailuresDisplay';

type FailuresOutboxSectionProps = {
  failures: OperationsFailures;
  ruleNames: ReadonlyMap<string, string>;
};

export function FailuresOutboxSection({
  failures,
  ruleNames,
}: FailuresOutboxSectionProps) {
  return (
    <section className="card" aria-labelledby="failures-heading">
      <h2 id="failures-heading">Failures and outbox</h2>
      <p className="muted small">
        Failed rule runs and triggers stay visible until resolved. Failed outbox
        requests linked to operations keep using the existing outbox retry; a
        manual rule retry reuses the same run id and deterministic request key.
      </p>

      <h3>Failed rule runs</h3>
      {failures.failedRuleRuns.length === 0 ? (
        <EmptyState>No failed rule runs.</EmptyState>
      ) : (
        <ul className="operations-list">
          {failures.failedRuleRuns.map((run) => (
            <li key={run.ruleRunId}>
              <p>
                {ruleLabel(ruleNames, run.ruleId, run.ruleVersion)} · {run.ruleRunId} ·{' '}
                <span className="badge">failed</span> · {run.failureCode ?? 'failed'}
              </p>
              <p className="small">
                <Link to="/settings#diagnostics-occurrences-heading">
                  Open diagnostics (trace {run.ruleRunId})
                </Link>
                {run.exceptionWorkItemId && (
                  <>
                    {' '}
                    · Exception item{' '}
                    <Link
                      to={`/operations/work-items/${encodeURIComponent(run.exceptionWorkItemId)}`}
                    >
                      {run.exceptionWorkItemId}
                    </Link>
                  </>
                )}
              </p>
            </li>
          ))}
        </ul>
      )}

      <h3>Failed triggers</h3>
      {failures.failedTriggers.length === 0 ? (
        <EmptyState>No failed triggers.</EmptyState>
      ) : (
        <ul className="operations-list">
          {failures.failedTriggers.map((trigger) => (
            <li key={trigger.triggerId}>
              <p>
                {trigger.triggerId} · {ruleLabel(ruleNames, trigger.ruleId, trigger.ruleVersion)} ·{' '}
                <span className="badge">failed</span> · {trigger.failureCode ?? 'failed'}
              </p>
              <p className="small">
                Attempt {trigger.attemptCount ?? 0} · next due{' '}
                {formatDateTime(trigger.nextDueAt)} ·{' '}
                <Link to="/settings#diagnostics-occurrences-heading">
                  Diagnose trigger failures
                </Link>
              </p>
            </li>
          ))}
        </ul>
      )}

      <h3>Failed outbox requests linked to operations</h3>
      {failures.failedOutboxRequests.length === 0 ? (
        <EmptyState>No failed outbox requests linked to operations.</EmptyState>
      ) : (
        <ul className="operations-list">
          {failures.failedOutboxRequests.map((request) => (
            <li key={request.outboxId}>
              <p>
                <strong>
                  {request.workflowId} v{request.workflowVersion}
                </strong>{' '}
                · <span className="badge">{request.status}</span> · key{' '}
                {request.requestKey}
              </p>
              <p className="small">
                {request.operationId ? (
                  <Link to={`/operations/${encodeURIComponent(request.operationId)}`}>
                    Operation {request.operationId}
                  </Link>
                ) : (
                  'No operation link'
                )}
                {request.workItemId && (
                  <>
                    {' '}
                    ·{' '}
                    <Link
                      to={`/operations/work-items/${encodeURIComponent(request.workItemId)}`}
                    >
                      Work item {request.workItemId}
                    </Link>
                  </>
                )}
              </p>
              <p className="small">
                Attempts {request.attempts} · last error {request.lastError ?? '—'} ·
                next attempt {formatDateTime(request.nextAttemptAt)}
              </p>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
