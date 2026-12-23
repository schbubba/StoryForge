import { useState, type FormEvent } from 'react';
import { Link, useNavigate } from 'react-router-dom';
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
  OperationsNav,
  displayValue,
  fieldEntries,
  formatDateTime,
  parseJsonObject,
} from './operations/shared';

export function OperationsTodayPage() {
  return (
    <SessionPermissionsBoundary>
      <OperationsTodayContent />
    </SessionPermissionsBoundary>
  );
}

function OperationsTodayContent() {
  const { can, permissions } = useSessionPermissions();
  const canRead = can('operations.read');
  const canWrite = can('operations.write');
  const navigate = useNavigate();
  const load = () =>
    Promise.all([
      operationsApi.operationsToday(),
      operationsApi.operationsOverdue(),
      operationsApi.atRiskView(),
      operationsApi.bottlenecks(),
      operationsApi.operations(),
      operationsApi.parties(),
      operationsApi.operationsHome().catch(() => null),
    ]).then(([today, overdue, atRisk, bottlenecks, operations, parties, home]) => ({
      today,
      overdue,
      atRisk,
      bottlenecks,
      operations: operations.items,
      parties: parties.items,
      home,
    }));
  const { data, error, busy, reload } = useAsyncLoad(load, canRead);
  const [operationTypeKey, setOperationTypeKey] = useState('engagement');
  const [title, setTitle] = useState('');
  const [fieldsText, setFieldsText] = useState(
    '{"engagement_summary":"","service_line":"advisory"}',
  );
  const [selectedPartyId, setSelectedPartyId] = useState('');
  const [partyName, setPartyName] = useState('');
  const [partyKind, setPartyKind] = useState('organization');
  const [partyError, setPartyError] = useState<string | null>(null);
  const [partyBusy, setPartyBusy] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);

  if (!canRead) {
    return (
      <>
        <PageHeader title="Operations today" />
        <PermissionDenied>
          {permissionRequiredText(
            'Viewing operations',
            'operations.read',
            permissions,
          ) ?? 'Operations need the operations.read permission.'}
        </PermissionDenied>
      </>
    );
  }

  const submitOperation = async (event: FormEvent) => {
    event.preventDefault();
    setFormError(null);
    let fields: Record<string, unknown>;
    try {
      fields = parseJsonObject(fieldsText);
    } catch (cause) {
      setFormError(cause instanceof Error ? cause.message : 'Invalid fields.');
      return;
    }
    setSubmitting(true);
    try {
      const created = await operationsApi.createOperation({
        operationTypeKey: operationTypeKey.trim(),
        title: title.trim(),
        partyId: selectedPartyId || undefined,
        fields,
      });
      setTitle('');
      navigate(`/operations/${encodeURIComponent(created.operationId)}`);
    } catch (cause) {
      setFormError(
        cause instanceof Error ? cause.message : 'Could not create operation.',
      );
    } finally {
      setSubmitting(false);
    }
  };

  const submitParty = async (event: FormEvent) => {
    event.preventDefault();
    setPartyError(null);
    setPartyBusy(true);
    try {
      const created = await operationsApi.createParty({
        displayName: partyName.trim(),
        kind: partyKind,
      });
      setPartyName('');
      setSelectedPartyId(created.partyId);
      reload();
    } catch (cause) {
      setPartyError(
        cause instanceof Error ? cause.message : 'Could not create client.',
      );
    } finally {
      setPartyBusy(false);
    }
  };

  return (
    <>
      <PageHeader
        title="Operations today"
        description="Work due in your local day, overdue items and waiting decisions."
      />
      <OperationsNav />
      {busy && !data && <LoadingState label="Loading today's operations…" />}
      {error && (
        <ErrorNotice
          error={error}
          title="Could not load operations"
          onRetry={reload}
        />
      )}
      {data && (
        <div className="operations-stack">
          {data.home && (
            <section className="card" aria-labelledby="attention-heading">
              <h2 id="attention-heading">Attention now</h2>
              <p className="muted small">
                {data.home.timeZone} · as of {formatDateTime(data.home.asOf)}
              </p>
              <div className="table-wrap">
                <table className="table">
                  <thead>
                    <tr>
                      <th>Signal</th>
                      <th>Count</th>
                      <th>Open</th>
                    </tr>
                  </thead>
                  <tbody>
                    <tr>
                      <th scope="row">Overdue work</th>
                      <td>{data.home.counts.overdueWorkItems}</td>
                      <td>
                        <Link to="/operations/work-items?view=overdue">View overdue work</Link>
                      </td>
                    </tr>
                    <tr>
                      <th scope="row">At-risk commitments</th>
                      <td>{data.home.counts.atRiskCommitments}</td>
                      <td>
                        <Link to="/operations#at-risk-heading">View at-risk commitments</Link>
                      </td>
                    </tr>
                    <tr>
                      <th scope="row">Breached commitments</th>
                      <td>{data.home.counts.breachedCommitments}</td>
                      <td>
                        <Link to="/operations#at-risk-heading">View breached commitments</Link>
                      </td>
                    </tr>
                    <tr>
                      <th scope="row">Unclaimed queue work</th>
                      <td>{data.home.counts.unclaimedQueueWork}</td>
                      <td>
                        <Link to="/operations/work-items?view=unclaimed">View unclaimed queue work</Link>
                      </td>
                    </tr>
                    <tr>
                      <th scope="row">Failed linked runs</th>
                      <td>{data.home.counts.failedLinkedRuns}</td>
                      <td>
                        <Link to="/operations/work-items">Review linked work items</Link>
                      </td>
                    </tr>
                    <tr>
                      <th scope="row">Waiting decisions</th>
                      <td>{data.home.counts.waitingDecisions}</td>
                      <td>
                        <Link to="/operations/decisions">Review decisions</Link>
                      </td>
                    </tr>
                    <tr>
                      <th scope="row">Failed rules</th>
                      <td>{data.home.counts.failedRuleRuns}</td>
                      <td>
                        <Link to="/operations/rules">View rule failures</Link>
                      </td>
                    </tr>
                    <tr>
                      <th scope="row">Failed outbox actions</th>
                      <td>{data.home.counts.failedIntegrationActions}</td>
                      <td>
                        <Link to="/operations/integrations">View integration failures</Link>
                      </td>
                    </tr>
                    <tr>
                      <th scope="row">Reservation conflicts</th>
                      <td>{data.home.counts.reservationConflicts}</td>
                      <td>
                        <Link to="/operations/resources">View reservations</Link>
                      </td>
                    </tr>
                    <tr>
                      <th scope="row">Open work items</th>
                      <td>{data.home.counts.openWorkItems}</td>
                      <td>
                        <Link to="/operations/work-items">View all work items</Link>
                      </td>
                    </tr>
                  </tbody>
                </table>
              </div>
            </section>
          )}
          <section className="card" aria-labelledby="today-due-heading">
            <h2 id="today-due-heading">Due today</h2>
            <p className="muted small">
              {data.today.timeZone} · {formatDateTime(data.today.dayStart)} to{' '}
              {formatDateTime(data.today.dayEnd)}
            </p>
            {data.today.dueToday.length === 0 ? (
              <EmptyState>Nothing is due today.</EmptyState>
            ) : (
              <div className="table-wrap">
                <table className="table">
                  <thead>
                    <tr>
                      <th>Work item</th>
                      <th>Status</th>
                      <th>Due</th>
                    </tr>
                  </thead>
                  <tbody>
                    {data.today.dueToday.map((item) => (
                      <tr key={item.workItemId}>
                        <td>
                          <Link
                            to={`/operations/work-items/${encodeURIComponent(item.workItemId)}`}
                          >
                            {item.title}
                          </Link>
                        </td>
                        <td>
                          <span className="badge">{item.status}</span>
                        </td>
                        <td>{formatDateTime(item.dueAt)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
            <h3>Due commitments</h3>
            {data.today.dueCommitments.length === 0 ? (
              <EmptyState>No commitments are due today.</EmptyState>
            ) : (
              <ul>
                {data.today.dueCommitments.map((commitment) => (
                  <li key={commitment.commitmentId}>
                    {commitment.title || commitment.kind} ·{' '}
                    {commitment.state} · due {formatDateTime(commitment.dueAt)}{' '}
                    ·{' '}
                    <Link
                      to={`/operations/${encodeURIComponent(commitment.operationId)}`}
                    >
                      operation
                    </Link>
                  </li>
                ))}
              </ul>
            )}
            <h3>Waiting decisions</h3>
            {data.today.waitingDecisions.length === 0 ? (
              <EmptyState>No decisions are waiting.</EmptyState>
            ) : (
              <ul>
                {data.today.waitingDecisions.map((item) => (
                  <li key={item.decision.decisionId}>
                    <Link to="/operations/decisions">{item.decision.prompt}</Link>{' '}
                    · {item.workItemTitle} ({item.workItemStatus})
                  </li>
                ))}
              </ul>
            )}
          </section>

          <section className="card" aria-labelledby="overdue-heading">
            <h2 id="overdue-heading">Overdue</h2>
            {data.overdue.workItems.length === 0 &&
            data.overdue.commitments.length === 0 &&
            data.overdue.decisions.length === 0 ? (
              <EmptyState>Nothing is overdue.</EmptyState>
            ) : (
              <>
                {data.overdue.workItems.length > 0 && (
                  <>
                    <h3>Work items</h3>
                    <ul>
                      {data.overdue.workItems.map((item) => (
                        <li key={item.workItemId}>
                          <Link
                            to={`/operations/work-items/${encodeURIComponent(item.workItemId)}`}
                          >
                            {item.title}
                          </Link>{' '}
                          · due {formatDateTime(item.dueAt)}
                        </li>
                      ))}
                    </ul>
                  </>
                )}
                {data.overdue.commitments.length > 0 && (
                  <>
                    <h3>Commitments</h3>
                    <ul>
                      {data.overdue.commitments.map((commitment) => (
                        <li key={commitment.commitmentId}>
                          {commitment.title || commitment.kind} · due{' '}
                          {formatDateTime(commitment.dueAt)}
                        </li>
                      ))}
                    </ul>
                  </>
                )}
                {data.overdue.decisions.length > 0 && (
                  <>
                    <h3>Decisions</h3>
                    <ul>
                      {data.overdue.decisions.map((item) => (
                        <li key={item.decision.decisionId}>
                          <Link to="/operations/decisions">
                            {item.decision.prompt}
                          </Link>{' '}
                          · {item.workItemTitle} · due{' '}
                          {formatDateTime(item.decision.dueAt)}
                        </li>
                      ))}
                    </ul>
                  </>
                )}
              </>
            )}
          </section>

          <section className="card" aria-labelledby="at-risk-heading">
            <h2 id="at-risk-heading">At risk</h2>
            <p className="muted small">
              {data.atRisk.timeZone} · as of {formatDateTime(data.atRisk.asOf)}
            </p>
            {data.atRisk.items.length === 0 ? (
              <EmptyState>No commitments are at risk.</EmptyState>
            ) : (
              <ul>
                {data.atRisk.items.map((item) => (
                  <li key={item.commitment.commitmentId}>
                    {item.commitment.title || item.commitment.kind} ·{' '}
                    {item.riskStatus} ({item.reasonCode}) · due{' '}
                    {formatDateTime(
                      item.effectiveDueAt ?? item.commitment.effectiveDueAt ?? item.commitment.dueAt,
                    )}{' '}
                    ·{' '}
                    <Link
                      to={`/operations/${encodeURIComponent(item.commitment.operationId)}`}
                    >
                      operation
                    </Link>
                  </li>
                ))}
              </ul>
            )}
          </section>

          <section className="card" aria-labelledby="bottlenecks-heading">
            <h2 id="bottlenecks-heading">Bottlenecks</h2>
            <p className="muted small">
              {data.bottlenecks.timeZone} · as of{' '}
              {formatDateTime(data.bottlenecks.asOf)}
            </p>
            <p>
              Open work {data.bottlenecks.openWorkItems} · overdue work{' '}
              {data.bottlenecks.overdueWorkItems} · upcoming due{' '}
              {data.bottlenecks.upcomingDueWorkItems} · overdue commitments{' '}
              {data.bottlenecks.overdueCommitments} · open decisions{' '}
              {data.bottlenecks.openDecisions} · oldest open{' '}
              {data.bottlenecks.oldestOpenAgeSeconds}s
            </p>
            {data.bottlenecks.queues.length === 0 ? (
              <EmptyState>No queue bottlenecks.</EmptyState>
            ) : (
              <div className="table-wrap">
                <table className="table">
                  <thead>
                    <tr>
                      <th>Queue</th>
                      <th>Open</th>
                      <th>Overdue</th>
                      <th>Oldest age</th>
                    </tr>
                  </thead>
                  <tbody>
                    {data.bottlenecks.queues.map((queue) => (
                      <tr key={queue.queueId}>
                        <td>
                          <Link
                            to={`/operations/queues/${encodeURIComponent(queue.queueId)}`}
                          >
                            {queue.name}
                          </Link>
                        </td>
                        <td>{queue.openItems}</td>
                        <td>{queue.overdueItems}</td>
                        <td>{queue.oldestOpenAgeSeconds}s</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </section>

          <section className="card" aria-labelledby="clients-heading">
            <h2 id="clients-heading">Clients</h2>
            {data.parties.length === 0 ? (
              <EmptyState>No clients yet.</EmptyState>
            ) : (
              <ul>
                {data.parties.map((party) => (
                  <li key={party.partyId}>
                    {party.displayName} ({party.kind})
                  </li>
                ))}
              </ul>
            )}
            {canWrite && (
              <form className="operations-form" onSubmit={submitParty}>
                <label className="field">
                  <span>Client name</span>
                  <input
                    value={partyName}
                    onChange={(event) => setPartyName(event.target.value)}
                    required
                  />
                </label>
                <label className="field">
                  <span>Client kind</span>
                  <select
                    value={partyKind}
                    onChange={(event) => setPartyKind(event.target.value)}
                  >
                    <option value="organization">organization</option>
                    <option value="person">person</option>
                  </select>
                </label>
                {partyError && (
                  <ErrorNotice message={partyError} title="Could not create client" />
                )}
                <div className="actions">
                  <button className="primary" type="submit" disabled={partyBusy}>
                    {partyBusy ? 'Creating…' : 'Create client'}
                  </button>
                </div>
              </form>
            )}
          </section>

          <section className="card" aria-labelledby="operations-list-heading">
            <h2 id="operations-list-heading">Operations</h2>
            {data.operations.length === 0 ? (
              <EmptyState>No operations yet.{canWrite ? ' Create one below.' : ''}</EmptyState>
            ) : (
              <div className="table-wrap">
                <table className="table">
                  <thead>
                    <tr>
                      <th>Operation</th>
                      <th>Type</th>
                      <th>State</th>
                      <th>Fields</th>
                    </tr>
                  </thead>
                  <tbody>
                    {data.operations.map((operation) => (
                      <tr key={operation.operationId}>
                        <td>
                          <Link
                            to={`/operations/${encodeURIComponent(operation.operationId)}`}
                          >
                            {operation.title}
                          </Link>
                        </td>
                        <td>{operation.operationTypeKey}</td>
                        <td>
                          <span className="badge">{operation.state}</span>
                        </td>
                        <td>
                          {fieldEntries(operation.fields)
                            .slice(0, 3)
                            .map(([key, value]) => `${key}: ${displayValue(value)}`)
                            .join(' · ') || '—'}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
            {canWrite ? (
              <form className="operations-form" onSubmit={submitOperation}>
                <h3>New operation</h3>
                <label className="field">
                  <span>Operation type key</span>
                  <input
                    value={operationTypeKey}
                    onChange={(event) => setOperationTypeKey(event.target.value)}
                    required
                  />
                </label>
                <label className="field">
                  <span>Client (party, optional)</span>
                  <select
                    value={selectedPartyId}
                    onChange={(event) => setSelectedPartyId(event.target.value)}
                  >
                    <option value="">No client</option>
                    {data.parties.map((party) => (
                      <option key={party.partyId} value={party.partyId}>
                        {party.displayName}
                      </option>
                    ))}
                  </select>
                </label>
                <label className="field">
                  <span>Title</span>
                  <input
                    value={title}
                    onChange={(event) => setTitle(event.target.value)}
                    required
                  />
                </label>
                <label className="field">
                  <span>Fields (JSON)</span>
                  <textarea
                    rows={3}
                    value={fieldsText}
                    onChange={(event) => setFieldsText(event.target.value)}
                  />
                </label>
                {formError && (
                  <ErrorNotice message={formError} title="Could not create operation" />
                )}
                <div className="actions">
                  <button className="primary" type="submit" disabled={submitting}>
                    {submitting ? 'Creating…' : 'Create operation'}
                  </button>
                </div>
              </form>
            ) : (
              <p className="muted small">
                Creating operations needs the operations.write permission.
              </p>
            )}
          </section>
        </div>
      )}
    </>
  );
}
