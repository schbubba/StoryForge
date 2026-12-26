import { useEffect, useState, type FormEvent } from 'react';
import { useSearchParams } from 'react-router-dom';
import {
  operationsApi,
  type BusinessEvent,
  type Rule,
  type RuleDryRunResult,
  type RuleSummary,
} from '../api/operationsApi';
import {
  ErrorNotice,
  LoadingState,
  PermissionDenied,
} from '../components/Feedback';
import { PageHeader } from '../components/PageHeader';
import { useDeepLinkFocus } from '../lib/deepLinkFocus';
import { permissionRequiredText } from '../lib/permissions';
import {
  SessionPermissionsBoundary,
  useSessionPermissions,
} from '../lib/sessionPermissions';
import { useAsyncLoad } from '../lib/useAsyncLoad';
import { OperationsNav } from './operations/shared';
import { FailuresOutboxSection } from './RulesFailuresFailuresSection';
import { RecentEventsSection } from './RulesFailuresEventsSection';
import { RuleRunsSection } from './RulesFailuresRunsSection';
import { RuleTriggersSection } from './RulesFailuresTriggersSection';
import { RuleVersionsSection } from './RulesFailuresVersionsSection';
import { errorText } from './rulesFailuresDisplay';

export function RulesFailuresPage() {
  return (
    <SessionPermissionsBoundary>
      <RulesFailuresContent />
    </SessionPermissionsBoundary>
  );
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
  const [searchParams] = useSearchParams();
  const selectedTriggerId = searchParams.get('trigger') ?? '';
  useDeepLinkFocus(
    selectedTriggerId ? `trigger-${selectedTriggerId}` : null,
    Boolean(data),
  );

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

          <RuleVersionsSection
            rules={data.rules}
            selectedRule={selectedRule}
            versions={versions}
            versionsBusy={versionsBusy}
            versionsError={versionsError}
            selectedVersionDefinition={selectedVersionDefinition}
            dryRunEventType={dryRunEventType}
            dryRunSubjectId={dryRunSubjectId}
            dryRunResult={dryRunResult}
            canManage={canManage}
            busyAction={busyAction}
            ruleNames={ruleNames}
            onSelectRule={setSelectedRuleId}
            onToggleRule={(rule) => void toggleRule(rule)}
            onSelectVersion={setSelectedVersion}
            onDryRunEventTypeChange={setDryRunEventType}
            onDryRunSubjectIdChange={setDryRunSubjectId}
            onSubmitDryRun={submitDryRun}
          />
          <RuleTriggersSection
            triggers={data.triggers}
            canManage={canManage}
            busyAction={busyAction}
            ruleNames={ruleNames}
            onRetryTrigger={(triggerId) => void retryTrigger(triggerId)}
            selectedTriggerId={selectedTriggerId}
          />
          <RuleRunsSection
            runs={data.runs}
            canManage={canManage}
            busyAction={busyAction}
            ruleNames={ruleNames}
            onRetryRun={(ruleRunId) => void retryRun(ruleRunId)}
          />
          <FailuresOutboxSection failures={data.failures} ruleNames={ruleNames} />
          <RecentEventsSection
            events={data.events}
            canReadEvents={canReadEvents}
          />
        </div>
      )}
    </>
  );
}
