import { useEffect, useState, type FormEvent } from 'react';
import { Link, useParams } from 'react-router-dom';
import { operationsApi } from '../api/operationsApi';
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
  ArtifactEvidenceList,
  LinkedRunList,
  OperationsNav,
  TimelineList,
  displayValue,
  formatDateTime,
} from './operations/shared';
import { RecordDecisionForm } from './operations/RecordDecisionForm';

export function WorkItemDetailPage() {
  const { workItemId = '' } = useParams();
  return (
    <SessionPermissionsBoundary>
      <WorkItemDetailContent key={workItemId} workItemId={workItemId} />
    </SessionPermissionsBoundary>
  );
}

function WorkItemDetailContent({ workItemId }: { workItemId: string }) {
  const { can, permissions, identity } = useSessionPermissions();
  const canRead = can('operations.read');
  const canWrite = can('operations.work.write');
  const canAssign = can('operations.work.assign');
  const canDecide = can('operations.decision.review');
  const load = () =>
    Promise.all([
      operationsApi.workItem(workItemId),
      operationsApi.workItemDecisions(workItemId),
      operationsApi.queues(),
      operationsApi.teams(),
      operationsApi.workItemRuns(workItemId),
      operationsApi.workItemEvidence(workItemId),
      operationsApi.workItemTimeline(workItemId),
    ]).then(([item, decisions, queues, teams, runs, evidence, timeline]) => ({
      item,
      decisions: decisions.items,
      queues: queues.items,
      teams: teams.items,
      runs: runs.items,
      runRequests: runs.requests,
      evidence: evidence.items,
      timeline: timeline.items,
    }));
  const { data, error, busy, reload } = useAsyncLoad(load, canRead);
  const [assigneeType, setAssigneeType] = useState('person');
  const [assigneeId, setAssigneeId] = useState(identity?.userId ?? '');
  const [targetStatus, setTargetStatus] = useState('in_progress');
  const [blockedReason, setBlockedReason] = useState('');
  const [prompt, setPrompt] = useState('');
  const [decisionDueAt, setDecisionDueAt] = useState('');
  const [actionError, setActionError] = useState<string | null>(null);
  const [busyAction, setBusyAction] = useState<string | null>(null);

  useEffect(() => {
    const id = identity?.userId;
    if (id) {
      setAssigneeId((current) => current || id);
    }
  }, [identity?.userId]);

  if (!canRead) {
    return (
      <>
        <PageHeader title="Work item" />
        <PermissionDenied>
          {permissionRequiredText(
            'Viewing a work item',
            'operations.read',
            permissions,
          ) ?? 'Operations need the operations.read permission.'}
        </PermissionDenied>
      </>
    );
  }

  const runAction = async (
    name: string,
    action: () => Promise<unknown>,
  ): Promise<boolean> => {
    setActionError(null);
    setBusyAction(name);
    try {
      await action();
      reload();
      return true;
    } catch (cause) {
      setActionError(
        cause instanceof Error ? cause.message : 'The action did not complete.',
      );
      return false;
    } finally {
      setBusyAction(null);
    }
  };

  const submitAssign = (event: FormEvent) => {
    event.preventDefault();
    if (!data) {
      return;
    }
    const body = {
      assigneeType,
      assigneeId: assigneeId.trim(),
      expectedVersion: data.item.version,
    };
    void runAction('assign', () =>
      data.item.assigneeType
        ? operationsApi.reassignWorkItem(workItemId, body)
        : operationsApi.assignWorkItem(workItemId, body),
    );
  };

  const submitTransition = (event: FormEvent) => {
    event.preventDefault();
    if (!data) {
      return;
    }
    void runAction('transition', () =>
      operationsApi.transitionWorkItem(workItemId, {
        status: targetStatus,
        blockedReasonCode: blockedReason.trim() || undefined,
        expectedVersion: data.item.version,
      }),
    );
  };

  const submitComplete = () => {
    if (!data) {
      return;
    }
    void runAction('complete', () =>
      operationsApi.completeWorkItem(workItemId, data.item.version),
    );
  };

  const submitDecisionRequest = (event: FormEvent) => {
    event.preventDefault();
    if (!data) {
      return;
    }
    let due: string | undefined;
    if (decisionDueAt.trim()) {
      const parsed = new Date(decisionDueAt.trim());
      if (Number.isNaN(parsed.getTime())) {
        setActionError('Decision due time must be an ISO 8601 date-time.');
        return;
      }
      due = parsed.toISOString();
    }
    void runAction('decision', () =>
      operationsApi.requestWorkItemDecision(workItemId, {
        prompt: prompt.trim(),
        dueAt: due,
        expectedVersion: data.item.version,
      }),
    ).then((ok) => {
      if (ok) {
        setPrompt('');
      }
    });
  };

  return (
    <>
      <PageHeader
        title={data?.item.title ?? 'Work item'}
        back={{ to: '/operations/work-items', label: 'Work items' }}
      />
      <OperationsNav />
      {busy && !data && <LoadingState label="Loading work item…" />}
      {error && (
        <ErrorNotice
          error={error}
          title="Could not load work item"
          onRetry={reload}
        />
      )}
      {data && (
        <div className="operations-stack">
          <section className="card">
            <h2>Details</h2>
            <p>
              Status: <span className="badge">{data.item.status}</span> ·
              Priority: {data.item.priority} · Version: {data.item.version}
            </p>
            <dl className="operations-details">
              <dt>Due</dt>
              <dd>{formatDateTime(data.item.dueAt)}</dd>
              <dt>Assignee</dt>
              <dd>
                {data.item.assigneeType
                  ? `${data.item.assigneeType}: ${data.item.assigneeId ?? ''}`
                  : 'Unassigned'}
              </dd>
              <dt>Operation</dt>
              <dd>
                {data.item.operationId ? (
                  <Link
                    to={`/operations/${encodeURIComponent(data.item.operationId)}`}
                  >
                    {data.item.operationId}
                  </Link>
                ) : (
                  '—'
                )}
              </dd>
              <dt>Queue</dt>
              <dd>
                {data.item.queueId ? (
                  <Link
                    to={`/operations/queues/${encodeURIComponent(data.item.queueId)}`}
                  >
                    {data.item.queueId}
                  </Link>
                ) : (
                  '—'
                )}
              </dd>
              <dt>Description</dt>
              <dd>{displayValue(data.item.description)}</dd>
            </dl>
          </section>

          {actionError && (
            <ErrorNotice message={actionError} title="Action failed" />
          )}

          {canAssign && (
            <section className="card">
              <h2>Assign</h2>
              <form className="operations-form" onSubmit={submitAssign}>
                <label className="field">
                  <span>Assignee type</span>
                  <select
                    value={assigneeType}
                    onChange={(event) => {
                      const next = event.target.value;
                      setAssigneeType(next);
                      if (next === 'person') {
                        setAssigneeId(identity?.userId ?? '');
                      } else if (next === 'team') {
                        setAssigneeId(data.teams[0]?.teamId ?? '');
                      } else {
                        setAssigneeId(data.queues[0]?.queueId ?? '');
                      }
                    }}
                  >
                    <option value="person">person</option>
                    <option value="team">team</option>
                    <option value="queue">queue</option>
                  </select>
                </label>
                {assigneeType === 'team' ? (
                  <label className="field">
                    <span>Assignee ID</span>
                    <select
                      value={assigneeId}
                      onChange={(event) => setAssigneeId(event.target.value)}
                      required
                    >
                      <option value="">Select team…</option>
                      {data.teams.map((team) => (
                        <option key={team.teamId} value={team.teamId}>
                          {team.name}
                        </option>
                      ))}
                    </select>
                  </label>
                ) : assigneeType === 'queue' ? (
                  <label className="field">
                    <span>Assignee ID</span>
                    <select
                      value={assigneeId}
                      onChange={(event) => setAssigneeId(event.target.value)}
                      required
                    >
                      <option value="">Select queue…</option>
                      {data.queues.map((queue) => (
                        <option key={queue.queueId} value={queue.queueId}>
                          {queue.name}
                        </option>
                      ))}
                    </select>
                  </label>
                ) : (
                  <label className="field">
                    <span>Assignee ID</span>
                    <input
                      value={assigneeId}
                      onChange={(event) => setAssigneeId(event.target.value)}
                      required
                    />
                  </label>
                )}
                <div className="actions">
                  <button
                    className="primary"
                    type="submit"
                    disabled={busyAction === 'assign'}
                  >
                    {busyAction === 'assign' ? 'Assigning…' : 'Assign'}
                  </button>
                </div>
              </form>
            </section>
          )}

          {canWrite && (
            <section className="card">
              <h2>Transition</h2>
              <form className="operations-form" onSubmit={submitTransition}>
                <label className="field">
                  <span>Target status</span>
                  <select
                    value={targetStatus}
                    onChange={(event) => setTargetStatus(event.target.value)}
                  >
                    <option value="open">open</option>
                    <option value="in_progress">in_progress</option>
                    <option value="blocked">blocked</option>
                    <option value="waiting_for_decision">
                      waiting_for_decision
                    </option>
                    <option value="done">done</option>
                    <option value="cancelled">cancelled</option>
                  </select>
                </label>
                <label className="field">
                  <span>Blocked reason code (optional)</span>
                  <input
                    value={blockedReason}
                    onChange={(event) => setBlockedReason(event.target.value)}
                  />
                </label>
                <div className="actions">
                  <button
                    className="primary"
                    type="submit"
                    disabled={busyAction === 'transition'}
                  >
                    {busyAction === 'transition'
                      ? 'Transitioning…'
                      : 'Transition'}
                  </button>
                </div>
              </form>
            </section>
          )}

          <section className="card" aria-labelledby="work-item-completion-heading">
            <h2 id="work-item-completion-heading">Completion</h2>
            <p>
              {data.item.readyForCompletion
                ? 'All completion criteria are satisfied.'
                : 'Completion is blocked by the criteria below.'}
            </p>
            {(data.item.completionBlockers ?? []).length > 0 && (
              <ul className="operations-list">
                {data.item.completionBlockers.map((blocker) => (
                  <li key={blocker}>{blocker}</li>
                ))}
              </ul>
            )}
            {data.item.status !== 'done' &&
              data.item.status !== 'cancelled' &&
              canWrite && (
                <div className="actions">
                  <button
                    className="primary"
                    type="button"
                    disabled={
                      !data.item.readyForCompletion ||
                      busyAction === 'complete'
                    }
                    onClick={submitComplete}
                  >
                    {busyAction === 'complete'
                      ? 'Completing…'
                      : 'Complete work item'}
                  </button>
                </div>
              )}
          </section>

          <section className="card" aria-labelledby="work-item-runs-heading">
            <h2 id="work-item-runs-heading">Linked runs</h2>
            <LinkedRunList
              runs={data.runs}
              requests={data.runRequests}
            />
          </section>

          <section className="card" aria-labelledby="work-item-evidence-heading">
            <h2 id="work-item-evidence-heading">Artifact evidence</h2>
            <ArtifactEvidenceList items={data.evidence} />
          </section>

          <section className="card" aria-labelledby="work-item-timeline-heading">
            <h2 id="work-item-timeline-heading">Timeline</h2>
            <TimelineList entries={data.timeline} />
          </section>

          <section className="card">
            <h2>Decisions</h2>
            {data.decisions.length === 0 ? (
              <EmptyState>No decisions for this work item.</EmptyState>
            ) : (
              <ul className="operations-list">
                {data.decisions.map((decision) => (
                  <li key={decision.decisionId}>
                    <p>
                      <strong>{decision.prompt}</strong> ·{' '}
                      <span className="badge">{decision.status}</span>
                      {decision.outcome ? ` · ${decision.outcome}` : ''}
                      {decision.dueAt
                        ? ` · due ${formatDateTime(decision.dueAt)}`
                        : ''}
                    </p>
                    {decision.note && <p className="small">{decision.note}</p>}
                    {decision.status === 'open' && canDecide && (
                      <RecordDecisionForm
                        workItemId={workItemId}
                        decisionId={decision.decisionId}
                        onRecorded={reload}
                      />
                    )}
                  </li>
                ))}
              </ul>
            )}
            {canDecide ? (
              <form className="operations-form" onSubmit={submitDecisionRequest}>
                <h3>Request a decision</h3>
                <label className="field">
                  <span>Prompt</span>
                  <input
                    value={prompt}
                    onChange={(event) => setPrompt(event.target.value)}
                    required
                  />
                </label>
                <label className="field">
                  <span>Due at (ISO 8601, optional)</span>
                  <input
                    value={decisionDueAt}
                    onChange={(event) => setDecisionDueAt(event.target.value)}
                  />
                </label>
                <div className="actions">
                  <button
                    className="primary"
                    type="submit"
                    disabled={busyAction === 'decision'}
                  >
                    {busyAction === 'decision'
                      ? 'Requesting…'
                      : 'Request decision'}
                  </button>
                </div>
              </form>
            ) : (
              <p className="muted small">
                Requesting or recording decisions needs the
                operations.decision.review permission.
              </p>
            )}
          </section>
        </div>
      )}
    </>
  );
}
