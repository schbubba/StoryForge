import { useEffect, useState, type FormEvent } from 'react';
import { Link } from 'react-router-dom';
import {
  operationsApi,
  type BusinessEvent,
  type Rule,
  type RuleDryRunResult,
  type RuleSummary,
  type RuleTriggerDefinition,
} from '../api/operationsApi';
import {
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
} from '../components/Feedback';
import { PageHeader } from '../components/PageHeader';
import { permissionRequiredText } from '../lib/permissions';
import {
  SessionPermissionsBoundary,
  useSessionPermissions,
} from '../lib/sessionPermissions';
import { useAsyncLoad } from '../lib/useAsyncLoad';
import {
  OperationsNav,
  displayValue,
  fieldEntries,
  formatDateTime,
} from './operations/shared';

export function RulesFailuresPage() {
  return (
    <SessionPermissionsBoundary>
      <RulesFailuresContent />
    </SessionPermissionsBoundary>
  );
}

function triggerSummary(definition: RuleTriggerDefinition): string {
  if (definition.kind === 'event') {
    return `Event ${definition.eventType ?? '—'} from ${definition.source ?? 'any source'}`;
  }
  if (definition.fixedAt) {
    return `Fixed at ${formatDateTime(definition.fixedAt)}`;
  }
  if (definition.intervalSeconds) {
    return `Every ${definition.intervalSeconds}s${definition.timeZone ? ` (${definition.timeZone})` : ''}`;
  }
  if (definition.daysOfWeek?.length || definition.localTime) {
    return `Weekly ${(definition.daysOfWeek ?? []).join(', ') || '—'} at ${definition.localTime ?? '—'}${definition.timeZone ? ` (${definition.timeZone})` : ''}`;
  }
  if (definition.reference) {
    const offset = definition.offsetSeconds ?? 0;
    return `${offset >= 0 ? '+' : ''}${offset}s from ${definition.reference}${definition.referenceId ? ` (${definition.referenceId})` : ''}`;
  }
  return definition.kind;
}

function errorText(cause: unknown, fallback: string): string {
  return cause instanceof Error ? cause.message : fallback;
}

function RulesFailuresContent() {
  const { can, permissions } = useSessionPermissions();
  const canRead = can('operations.rules.read');
  const canManage = can('operations.rules.manage');
  const canReadEvents = can('operations.read');

  const load = () => {
    const events = canReadEvents
      ? operationsApi.businessEvents()
      : Promise.resolve({ items: [] as BusinessEvent[] });
    return Promise.all([
      operationsApi.rules(),
      operationsApi.triggers(),
      operationsApi.ruleRuns(),
      operationsApi.failures(),
      events,
    ]).then(([rules, triggers, runs, failures, eventsPage]) => ({
      rules: rules.items,
      triggers: triggers.items,
      runs: runs.items,
      failures,
      events: eventsPage.items,
    }));
  };
  const { data, error, busy, reload } = useAsyncLoad(load, canRead);

  const [selectedRuleId, setSelectedRuleId] = useState('');
  const [versions, setVersions] = useState<Rule[]>([]);
  const [versionsBusy, setVersionsBusy] = useState(false);
  const [versionsError, setVersionsError] = useState<string | null>(null);
  const [selectedVersion, setSelectedVersion] = useState<number | null>(null);
  const [dryRunEventType, setDryRunEventType] = useState('work_item.updated');
  const [dryRunSubjectId, setDryRunSubjectId] = useState('');
  const [dryRunResult, setDryRunResult] = useState<RuleDryRunResult | null>(null);
  const [busyAction, setBusyAction] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);

  useEffect(() => {
    if (!data || data.rules.length === 0) {
      return;
    }
    if (!data.rules.some((rule) => rule.ruleId === selectedRuleId)) {
      setSelectedRuleId(data.rules[0].ruleId);
    }
  }, [data, selectedRuleId]);

  useEffect(() => {
    if (!canRead || !selectedRuleId || !data) {
      setVersions([]);
      return;
    }
    const summary = data.rules.find((rule) => rule.ruleId === selectedRuleId);
    if (!summary) {
      setVersions([]);
      return;
    }
    let active = true;
    setVersionsBusy(true);
    setVersions([]);
    setVersionsError(null);
    setDryRunResult(null);
    setSelectedVersion(summary.currentVersion);
    Promise.all(
      Array.from({ length: summary.currentVersion }, (_, index) =>
        operationsApi.rule(selectedRuleId, index + 1),
      ),
    )
      .then((items) => {
        if (!active) {
          return;
        }
        const sorted = [...items].sort((left, right) => right.version - left.version);
        setVersions(sorted);
        const current = sorted.find((item) => item.version === summary.currentVersion);
        setDryRunEventType(current?.trigger.definition.eventType ?? 'work_item.updated');
        setDryRunSubjectId('');
      })
      .catch((cause: unknown) => {
        if (!active) {
          return;
        }
        setVersions([]);
        setVersionsError(errorText(cause, 'Could not load rule versions.'));
      })
      .finally(() => {
        if (active) {
          setVersionsBusy(false);
        }
      });
    return () => {
      active = false;
    };
  }, [canRead, data, selectedRuleId]);

  if (!canRead) {
    return (
      <>
        <PageHeader title="Rules and failures" />
        <PermissionDenied>
          {permissionRequiredText(
            'Viewing rules and failures',
            'operations.rules.read',
            permissions,
          ) ??
            'Rules and failures need the operations.rules.read permission.'}
        </PermissionDenied>
      </>
    );
  }

  const toggleRule = async (rule: RuleSummary) => {
    const enable = rule.status !== 'enabled';
    setBusyAction(`rule:${rule.ruleId}`);
    setNotice(null);
    setActionError(null);
    try {
      const updated = await operationsApi.setRuleEnabled(rule.ruleId, enable);
      setNotice(`${updated.name} is now ${updated.status}.`);
      reload();
    } catch (cause) {
      setActionError(errorText(cause, 'Could not change the rule state.'));
    } finally {
      setBusyAction(null);
    }
  };

  const retryRun = async (ruleRunId: string) => {
    setBusyAction(`run:${ruleRunId}`);
    setNotice(null);
    setActionError(null);
    try {
      await operationsApi.retryRuleRun(ruleRunId);
      setNotice(
        `Retry requested for rule run ${ruleRunId}. The same rule run id is reused.`,
      );
      reload();
    } catch (cause) {
      setActionError(errorText(cause, 'Could not retry the rule run.'));
    } finally {
      setBusyAction(null);
    }
  };

  const retryTrigger = async (triggerId: string) => {
    setBusyAction(`trigger:${triggerId}`);
    setNotice(null);
    setActionError(null);
    try {
      await operationsApi.retryTrigger(triggerId);
      setNotice(`Retry requested for trigger ${triggerId}.`);
      reload();
    } catch (cause) {
      setActionError(errorText(cause, 'Could not retry the trigger.'));
    } finally {
      setBusyAction(null);
    }
  };

  const submitDryRun = async (event: FormEvent) => {
    event.preventDefault();
    if (!selectedRuleId) {
      return;
    }
    const selected = data?.rules.find((rule) => rule.ruleId === selectedRuleId);
    const current = versions.find((item) => item.version === selected?.currentVersion);
    setBusyAction('dry-run');
    setNotice(null);
    setActionError(null);
    try {
      const subjectId = dryRunSubjectId.trim();
      const result = await operationsApi.dryRunRule(selectedRuleId, {
        eventType: dryRunEventType.trim(),
        source: current?.trigger.definition.source ?? undefined,
        subjectType:
          subjectId.trim().length > 0
            ? current?.trigger.definition.subjectType ?? 'work_item'
            : undefined,
        subjectId: subjectId || undefined,
      });
      setDryRunResult(result);
    } catch (cause) {
      setActionError(errorText(cause, 'Could not run the dry-run test.'));
    } finally {
      setBusyAction(null);
    }
  };

  const selectedRule = data?.rules.find((rule) => rule.ruleId === selectedRuleId);
  const selectedVersionDefinition = versions.find(
    (item) => item.version === (selectedVersion ?? selectedRule?.currentVersion),
  ) ?? versions[0];
  const ruleNames = new Map((data?.rules ?? []).map((rule) => [rule.ruleId, rule.name]));
  const labelForRule = (ruleId: string, version?: number) => {
    const name = ruleNames.get(ruleId) ?? ruleId;
    return version ? `${name} v${version}` : name;
  };

  return (
    <>
      <PageHeader
        title="Rules and failures"
        description="Rules, versions, triggers, rule runs, action results, failures and recent operations events. Rules are edited through the API; this view has no visual rule builder."
      />
      <OperationsNav />
      {busy && !data && <LoadingState label="Loading rules and failures…" />}
      {error && (
        <ErrorNotice
          error={error}
          title="Could not load rules and failures"
          onRetry={reload}
        />
      )}
      {data && (
        <div className="operations-stack">
          {notice && (
            <div className="notice notice-success" role="status">
              <p>{notice}</p>
            </div>
          )}
          {actionError && (
            <ErrorNotice message={actionError} title="Action failed" />
          )}
          {!canManage && (
            <p className="muted small">
              Enabling, disabling, dry-run tests and safe manual retries need the
              operations.rules.manage permission.
            </p>
          )}

          <section className="card" aria-labelledby="rules-heading">
            <h2 id="rules-heading">Rules and versions</h2>
            {data.rules.length === 0 ? (
              <EmptyState>No rules are defined yet. Rules are managed through the API.</EmptyState>
            ) : (
              <div className="table-wrap">
                <table className="table">
                  <thead>
                    <tr>
                      <th>Rule</th>
                      <th>Enabled state</th>
                      <th>Current version</th>
                      <th>Trigger</th>
                      <th>Automation identity</th>
                      <th>Actions</th>
                    </tr>
                  </thead>
                  <tbody>
                    {data.rules.map((rule) => (
                      <tr key={rule.ruleId}>
                        <td>
                          <strong>{rule.name}</strong>
                          <br />
                          <span className="muted small">{rule.ruleId}</span>
                        </td>
                        <td>
                          <span className="badge">{rule.status}</span>
                        </td>
                        <td>v{rule.currentVersion}</td>
                        <td>{rule.triggerKind}</td>
                        <td>{rule.automationIdentityId}</td>
                        <td>
                          <div className="actions">
                            <button
                              type="button"
                              onClick={() => setSelectedRuleId(rule.ruleId)}
                            >
                              View versions for {rule.name}
                            </button>
                            {canManage && (
                              <button
                                type="button"
                                className={rule.status === 'enabled' ? 'danger' : undefined}
                                disabled={busyAction !== null}
                                onClick={() => void toggleRule(rule)}
                              >
                                {rule.status === 'enabled' ? 'Disable' : 'Enable'}{' '}
                                {rule.name}
                              </button>
                            )}
                          </div>
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}

            {selectedRule && (
              <div>
                <h3>{selectedRule.name} versions</h3>
                {versionsBusy && <LoadingState label="Loading rule versions…" />}
                {versionsError && (
                  <ErrorNotice
                    message={versionsError}
                    title="Could not load rule versions"
                  />
                )}
                {!versionsBusy && !versionsError && versions.length === 0 && (
                  <EmptyState>No versions are visible for this rule.</EmptyState>
                )}
                {versions.length > 0 && (
                  <div className="table-wrap">
                    <table className="table">
                      <thead>
                        <tr>
                          <th>Version</th>
                          <th>Created</th>
                          <th>Trigger</th>
                          <th>Actions</th>
                          <th />
                        </tr>
                      </thead>
                      <tbody>
                        {versions.map((version) => (
                          <tr key={version.version}>
                            <td>
                              v{version.version}{' '}
                              {version.version === version.currentVersion && (
                                <span className="badge">current</span>
                              )}
                            </td>
                            <td>{formatDateTime(version.versionCreatedAt)}</td>
                            <td>{triggerSummary(version.trigger.definition)}</td>
                            <td>
                              {version.actions.map((action) => action.kind).join(', ') || '—'}
                            </td>
                            <td>
                              <button
                                type="button"
                                onClick={() => setSelectedVersion(version.version)}
                              >
                                View version {version.version}
                              </button>
                            </td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                )}

                {selectedVersionDefinition && (
                  <div>
                    <h3>Version {selectedVersionDefinition.version} definition</h3>
                    <p className="small">
                      Trigger: {triggerSummary(selectedVersionDefinition.trigger.definition)} ·
                      Conditions: {selectedVersionDefinition.conditions.length} · Actions:{' '}
                      {selectedVersionDefinition.actions.length}
                    </p>
                    {selectedVersionDefinition.conditions.length > 0 && (
                      <ul className="operations-list">
                        {selectedVersionDefinition.conditions.map((condition, index) => (
                          <li key={`${condition.path}-${index}`}>
                            <strong>{condition.path}</strong> {condition.operator}{' '}
                            {displayValue(condition.value ?? condition.valuePath)}
                          </li>
                        ))}
                      </ul>
                    )}
                    <ul className="operations-list">
                      {selectedVersionDefinition.actions.map((action, index) => (
                        <li key={`${action.kind}-${index}`}>
                          <strong>{action.kind}</strong>
                          {action.target && fieldEntries(action.target).length > 0 && (
                            <span className="small">
                              {' '}
                              · target {displayValue(action.target)}
                            </span>
                          )}
                          {action.fields && fieldEntries(action.fields).length > 0 && (
                            <span className="small">
                              {' '}
                              · fields {displayValue(action.fields)}
                            </span>
                          )}
                        </li>
                      ))}
                    </ul>
                  </div>
                )}

                {canManage && (
                  <form className="operations-form" onSubmit={submitDryRun}>
                    <h3>Dry-run test</h3>
                    <p className="muted small">
                      Evaluate the current version against a sample event. A dry-run
                      test has no side effects and does not emit action events.
                    </p>
                    <label>
                      Event type
                      <input
                        value={dryRunEventType}
                        onChange={(event) => setDryRunEventType(event.target.value)}
                        required
                      />
                    </label>
                    <label>
                      Subject ID (optional)
                      <input
                        value={dryRunSubjectId}
                        onChange={(event) => setDryRunSubjectId(event.target.value)}
                      />
                    </label>
                    <div className="actions">
                      <button type="submit" disabled={busyAction !== null}>
                        {busyAction === 'dry-run' ? 'Testing…' : 'Run dry-run test'}
                      </button>
                    </div>
                  </form>
                )}

                {dryRunResult && (
                  <div role="status">
                    <p className="small">
                      Dry-run result for {labelForRule(dryRunResult.ruleId, dryRunResult.version)}:{' '}
                      {dryRunResult.matched ? 'matched' : 'not matched'} · trigger{' '}
                      {dryRunResult.triggerMatched ? 'matched' : 'did not match'} ·{' '}
                      {dryRunResult.plannedActions.length} planned action(s).
                    </p>
                    {dryRunResult.conditions.length > 0 && (
                      <ul className="operations-list">
                        {dryRunResult.conditions.map((condition) => (
                          <li key={`${condition.index}-${condition.path}`}>
                            {condition.path} {condition.operator} ·{' '}
                            {condition.matched ? 'matched' : 'did not match'}
                          </li>
                        ))}
                      </ul>
                    )}
                  </div>
                )}
              </div>
            )}
          </section>

          <section className="card" aria-labelledby="triggers-heading">
            <h2 id="triggers-heading">Triggers</h2>
            {data.triggers.length === 0 ? (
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
                    {data.triggers.map((trigger) => {
                      const failed = trigger.status === 'failed';
                      return (
                        <tr key={trigger.triggerId}>
                          <td>{trigger.triggerId}</td>
                          <td>{labelForRule(trigger.ruleId, trigger.ruleVersion)}</td>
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
                                    onClick={() => void retryTrigger(trigger.triggerId)}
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

          <section className="card" aria-labelledby="rule-runs-heading">
            <h2 id="rule-runs-heading">Rule runs and action results</h2>
            {data.runs.length === 0 ? (
              <EmptyState>No rule runs yet.</EmptyState>
            ) : (
              <ul className="operations-list">
                {data.runs.map((run) => (
                  <li key={run.ruleRunId}>
                    <p>
                      <strong>{labelForRule(run.ruleId, run.ruleVersion)}</strong> ·{' '}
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
                            onClick={() => void retryRun(run.ruleRunId)}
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

          <section className="card" aria-labelledby="failures-heading">
            <h2 id="failures-heading">Failures and outbox</h2>
            <p className="muted small">
              Failed rule runs and triggers stay visible until resolved. Failed outbox
              requests linked to operations keep using the existing outbox retry; a
              manual rule retry reuses the same run id and deterministic request key.
            </p>

            <h3>Failed rule runs</h3>
            {data.failures.failedRuleRuns.length === 0 ? (
              <EmptyState>No failed rule runs.</EmptyState>
            ) : (
              <ul className="operations-list">
                {data.failures.failedRuleRuns.map((run) => (
                  <li key={run.ruleRunId}>
                    <p>
                      {labelForRule(run.ruleId, run.ruleVersion)} · {run.ruleRunId} ·{' '}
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
            {data.failures.failedTriggers.length === 0 ? (
              <EmptyState>No failed triggers.</EmptyState>
            ) : (
              <ul className="operations-list">
                {data.failures.failedTriggers.map((trigger) => (
                  <li key={trigger.triggerId}>
                    <p>
                      {trigger.triggerId} · {labelForRule(trigger.ruleId, trigger.ruleVersion)} ·{' '}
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
            {data.failures.failedOutboxRequests.length === 0 ? (
              <EmptyState>No failed outbox requests linked to operations.</EmptyState>
            ) : (
              <ul className="operations-list">
                {data.failures.failedOutboxRequests.map((request) => (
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

          <section className="card" aria-labelledby="events-heading">
            <h2 id="events-heading">Recent events</h2>
            {!canReadEvents ? (
              <p className="muted small">
                Viewing operations events needs the operations.read permission.
              </p>
            ) : data.events.length === 0 ? (
              <EmptyState>No operations events yet.</EmptyState>
            ) : (
              <div className="table-wrap">
                <table className="table">
                  <thead>
                    <tr>
                      <th>Event</th>
                      <th>Subject</th>
                      <th>Source</th>
                      <th>Occurred</th>
                      <th>Payload</th>
                    </tr>
                  </thead>
                  <tbody>
                    {data.events.map((event) => (
                      <tr key={event.sequence}>
                        <td>
                          <strong>{event.eventType}</strong>
                          {event.correlationId && (
                            <>
                              <br />
                              <span className="muted small">
                                correlation {event.correlationId}
                              </span>
                            </>
                          )}
                        </td>
                        <td>
                          {event.subjectType} {event.subjectId}
                        </td>
                        <td>{event.source}</td>
                        <td>{formatDateTime(event.occurredAt)}</td>
                        <td className="small">
                          {fieldEntries(event.payload)
                            .slice(0, 6)
                            .map(([key, value]) => `${key}=${displayValue(value)}`)
                            .join(' · ') || '—'}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </section>
        </div>
      )}
    </>
  );
}
