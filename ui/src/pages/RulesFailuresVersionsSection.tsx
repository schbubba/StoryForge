import type { FormEvent } from 'react';
import {
  type Rule,
  type RuleDryRunResult,
  type RuleSummary,
} from '../api/operationsApi';
import { EmptyState, ErrorNotice, LoadingState } from '../components/Feedback';
import {
  displayValue,
  fieldEntries,
  formatDateTime,
} from './operations/shared';
import { ruleLabel, triggerSummary } from './rulesFailuresDisplay';

type RuleVersionsSectionProps = {
  rules: RuleSummary[];
  selectedRule?: RuleSummary;
  versions: Rule[];
  versionsBusy: boolean;
  versionsError: string | null;
  selectedVersionDefinition?: Rule;
  dryRunEventType: string;
  dryRunSubjectId: string;
  dryRunResult: RuleDryRunResult | null;
  canManage: boolean;
  busyAction: string | null;
  ruleNames: ReadonlyMap<string, string>;
  onSelectRule: (ruleId: string) => void;
  onToggleRule: (rule: RuleSummary) => void;
  onSelectVersion: (version: number) => void;
  onDryRunEventTypeChange: (value: string) => void;
  onDryRunSubjectIdChange: (value: string) => void;
  onSubmitDryRun: (event: FormEvent) => void;
};

export function RuleVersionsSection({
  rules,
  selectedRule,
  versions,
  versionsBusy,
  versionsError,
  selectedVersionDefinition,
  dryRunEventType,
  dryRunSubjectId,
  dryRunResult,
  canManage,
  busyAction,
  ruleNames,
  onSelectRule,
  onToggleRule,
  onSelectVersion,
  onDryRunEventTypeChange,
  onDryRunSubjectIdChange,
  onSubmitDryRun,
}: RuleVersionsSectionProps) {
  return (
    <section className="card" aria-labelledby="rules-heading">
      <h2 id="rules-heading">Rules and versions</h2>
      {rules.length === 0 ? (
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
              {rules.map((rule) => (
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
                        onClick={() => onSelectRule(rule.ruleId)}
                      >
                        View versions for {rule.name}
                      </button>
                      {canManage && (
                        <button
                          type="button"
                          className={rule.status === 'enabled' ? 'danger' : undefined}
                          disabled={busyAction !== null}
                          onClick={() => onToggleRule(rule)}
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
                          onClick={() => onSelectVersion(version.version)}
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
            <form className="operations-form" onSubmit={onSubmitDryRun}>
              <h3>Dry-run test</h3>
              <p className="muted small">
                Evaluate the current version against a sample event. A dry-run
                test has no side effects and does not emit action events.
              </p>
              <label>
                Event type
                <input
                  value={dryRunEventType}
                  onChange={(event) => onDryRunEventTypeChange(event.target.value)}
                  required
                />
              </label>
              <label>
                Subject ID (optional)
                <input
                  value={dryRunSubjectId}
                  onChange={(event) => onDryRunSubjectIdChange(event.target.value)}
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
                Dry-run result for {ruleLabel(ruleNames, dryRunResult.ruleId, dryRunResult.version)}:{' '}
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
  );
}
