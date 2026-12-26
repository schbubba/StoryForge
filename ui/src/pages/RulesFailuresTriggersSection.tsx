import { Link } from 'react-router-dom';
import type { RuleTrigger } from '../api/operationsApi';
import { EmptyState } from '../components/Feedback';
import { formatDateTime } from './operations/shared';
import { ruleLabel, triggerSummary } from './rulesFailuresDisplay';

type RuleTriggersSectionProps = {
  triggers: RuleTrigger[];
  canManage: boolean;
  busyAction: string | null;
  ruleNames: ReadonlyMap<string, string>;
  onRetryTrigger: (triggerId: string) => void;
  selectedTriggerId?: string;
};

export function RuleTriggersSection({
  triggers,
  canManage,
  busyAction,
  ruleNames,
  onRetryTrigger,
  selectedTriggerId = '',
}: RuleTriggersSectionProps) {
  return (
    <section className="card" aria-labelledby="triggers-heading">
      <h2 id="triggers-heading">Triggers</h2>
      {triggers.length === 0 ? (
        <EmptyState>No triggers are defined yet.</EmptyState>
      ) : (
        <div className="table-wrap">
          <table className="table">
            <thead>
              <tr>
                <th>Trigger</th>
                <th>Rule</th>
                <th>Kind</th>
                <th>Enabled</th>
                <th>Status</th>
                <th>Schedule</th>
                <th>Next due</th>
                <th>Last fired</th>
                <th>Retries / catch-up</th>
                <th>Last result</th>
              </tr>
            </thead>
            <tbody>
              {triggers.map((trigger) => {
                const failed = trigger.status === 'failed';
                return (
                  <tr
                    key={trigger.triggerId}
                    id={`trigger-${trigger.triggerId}`}
                    tabIndex={
                      selectedTriggerId === trigger.triggerId ? -1 : undefined
                    }
                    aria-current={
                      selectedTriggerId === trigger.triggerId
                        ? 'true'
                        : undefined
                    }
                  >
                    <td>{trigger.triggerId}</td>
                    <td>{ruleLabel(ruleNames, trigger.ruleId, trigger.ruleVersion)}</td>
                    <td>{trigger.kind}</td>
                    <td>{trigger.enabled ? 'yes' : 'no'}</td>
                    <td>
                      <span className="badge">{trigger.status ?? '—'}</span>
                    </td>
                    <td>{triggerSummary(trigger.definition)}</td>
                    <td>{formatDateTime(trigger.nextDueAt)}</td>
                    <td>{formatDateTime(trigger.lastFiredAt)}</td>
                    <td>
                      attempt {trigger.attemptCount ?? 0}/{trigger.retryMaxAttempts ?? 3} ·
                      catch-up {trigger.catchUpPolicy ?? 'latest'} (
                      {trigger.catchUpLimit ?? 5})
                    </td>
                    <td>
                      {trigger.failureCode ? (
                        <span className="small">{trigger.failureCode}</span>
                      ) : (
                        <span className="small">{trigger.lastOutcome ?? '—'}</span>
                      )}
                      {failed && (
                        <div className="actions">
                          <Link to="/settings#diagnostics-occurrences-heading">
                            Diagnostics for {trigger.triggerId}
                          </Link>
                          {canManage && trigger.kind === 'time' && (
                            <button
                              type="button"
                              disabled={busyAction !== null}
                              onClick={() => onRetryTrigger(trigger.triggerId)}
                            >
                              Retry trigger {trigger.triggerId}
                            </button>
                          )}
                        </div>
                      )}
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}
