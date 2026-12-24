import { Link } from 'react-router-dom';
import type { RuleRun } from '../api/operationsApi';
import { EmptyState } from '../components/Feedback';
import { formatDateTime } from './operations/shared';
import { ruleLabel } from './rulesFailuresDisplay';

type RuleRunsSectionProps = {
  runs: RuleRun[];
  canManage: boolean;
  busyAction: string | null;
  ruleNames: ReadonlyMap<string, string>;
  onRetryRun: (ruleRunId: string) => void;
};

export function RuleRunsSection({
  runs,
  canManage,
  busyAction,
  ruleNames,
  onRetryRun,
}: RuleRunsSectionProps) {
  return (
    <section className="card" aria-labelledby="rule-runs-heading">
      <h2 id="rule-runs-heading">Rule runs and action results</h2>
      {runs.length === 0 ? (
        <EmptyState>No rule runs yet.</EmptyState>
      ) : (
        <ul className="operations-list">
          {runs.map((run) => (
            <li key={run.ruleRunId}>
              <p>
                <strong>{ruleLabel(ruleNames, run.ruleId, run.ruleVersion)}</strong> ·{' '}
                <span className="badge">{run.status}</span> · run {run.ruleRunId}
              </p>
              <p className="small">
                Key {run.triggerOrEventKey} · attempts {run.attemptCount} · outcome{' '}
                {run.outcome ?? '—'} · failure {run.failureCode ?? '—'} · updated{' '}
                {formatDateTime(run.updatedAt)}
              </p>
              {run.exceptionWorkItemId && (
                <p className="small">
                  Exception item:{' '}
                  <Link
                    to={`/operations/work-items/${encodeURIComponent(run.exceptionWorkItemId)}`}
                  >
                    {run.exceptionWorkItemId}
                  </Link>
                </p>
              )}
              {run.status === 'failed' && (
                <p className="small">
                  <Link to="/settings#diagnostics-occurrences-heading">
                    Open diagnostics (trace {run.ruleRunId})
                  </Link>{' '}
                  ·{' '}
                  {canManage ? (
                    <button
                      type="button"
                      disabled={busyAction !== null}
                      onClick={() => onRetryRun(run.ruleRunId)}
                    >
                      Retry run {run.ruleRunId}
                    </button>
                  ) : (
                    'Manual retry needs the operations.rules.manage permission.'
                  )}
                </p>
              )}
              {run.actions.length > 0 && (
                <div className="table-wrap">
                  <table className="table">
                    <thead>
                      <tr>
                        <th>Action</th>
                        <th>Action status</th>
                        <th>Target</th>
                        <th>Result code</th>
                        <th>Result</th>
                      </tr>
                    </thead>
                    <tbody>
                      {run.actions.map((action) => (
                        <tr key={action.ruleRunActionId}>
                          <td>{action.actionKind}</td>
                          <td>
                            <span className="badge">{action.status}</span>
                          </td>
                          <td>
                            {action.targetType || action.targetId
                              ? `${action.targetType ?? ''} ${action.targetId ?? ''}`.trim()
                              : '—'}
                          </td>
                          <td>{action.resultCode ?? '—'}</td>
                          <td>
                            <code>{action.resultJson}</code>
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
