import { Link } from 'react-router-dom';
import type {
  AtRiskView,
  BottleneckView,
  OperationsHome,
  OverdueView,
  TodayView,
} from '../api/operationsApi';
import { EmptyState } from '../components/Feedback';
import { formatDateTime } from './operations/shared';

export function AttentionNowSection({ home }: { home: OperationsHome }) {
  return (
    <section className="card" aria-labelledby="attention-heading">
      <h2 id="attention-heading">Attention now</h2>
      <p className="muted small">
        {home.timeZone} · as of {formatDateTime(home.asOf)}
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
              <td>{home.counts.overdueWorkItems}</td>
              <td>
                <Link to="/operations/work-items?view=overdue">View overdue work</Link>
              </td>
            </tr>
            <tr>
              <th scope="row">At-risk commitments</th>
              <td>{home.counts.atRiskCommitments}</td>
              <td>
                <Link to="/operations#at-risk-heading">View at-risk commitments</Link>
              </td>
            </tr>
            <tr>
              <th scope="row">Breached commitments</th>
              <td>{home.counts.breachedCommitments}</td>
              <td>
                <Link to="/operations#at-risk-heading">View breached commitments</Link>
              </td>
            </tr>
            <tr>
              <th scope="row">Unclaimed queue work</th>
              <td>{home.counts.unclaimedQueueWork}</td>
              <td>
                <Link to="/operations/work-items?view=unclaimed">View unclaimed queue work</Link>
              </td>
            </tr>
            <tr>
              <th scope="row">Failed linked runs</th>
              <td>{home.counts.failedLinkedRuns}</td>
              <td>
                <Link to="/operations/work-items">Review linked work items</Link>
              </td>
            </tr>
            <tr>
              <th scope="row">Waiting decisions</th>
              <td>{home.counts.waitingDecisions}</td>
              <td>
                <Link to="/operations/decisions">Review decisions</Link>
              </td>
            </tr>
            <tr>
              <th scope="row">Failed rules</th>
              <td>{home.counts.failedRuleRuns}</td>
              <td>
                <Link to="/operations/rules">View rule failures</Link>
              </td>
            </tr>
            <tr>
              <th scope="row">Failed outbox actions</th>
              <td>{home.counts.failedIntegrationActions}</td>
              <td>
                <Link to="/operations/integrations">View integration failures</Link>
              </td>
            </tr>
            <tr>
              <th scope="row">Reservation conflicts</th>
              <td>{home.counts.reservationConflicts}</td>
              <td>
                <Link to="/operations/resources">View reservations</Link>
              </td>
            </tr>
            <tr>
              <th scope="row">Open work items</th>
              <td>{home.counts.openWorkItems}</td>
              <td>
                <Link to="/operations/work-items">View all work items</Link>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
    </section>
  );
}

export function DueTodaySection({ today }: { today: TodayView }) {
  return (
    <section className="card" aria-labelledby="today-due-heading">
      <h2 id="today-due-heading">Due today</h2>
      <p className="muted small">
        {today.timeZone} · {formatDateTime(today.dayStart)} to{' '}
        {formatDateTime(today.dayEnd)}
      </p>
      {today.dueToday.length === 0 ? (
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
              {today.dueToday.map((item) => (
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
      {today.dueCommitments.length === 0 ? (
        <EmptyState>No commitments are due today.</EmptyState>
      ) : (
        <ul>
          {today.dueCommitments.map((commitment) => (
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
      {today.waitingDecisions.length === 0 ? (
        <EmptyState>No decisions are waiting.</EmptyState>
      ) : (
        <ul>
          {today.waitingDecisions.map((item) => (
            <li key={item.decision.decisionId}>
              <Link to="/operations/decisions">{item.decision.prompt}</Link>{' '}
              · {item.workItemTitle} ({item.workItemStatus})
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

export function OverdueSection({ overdue }: { overdue: OverdueView }) {
  return (
    <section className="card" aria-labelledby="overdue-heading">
      <h2 id="overdue-heading">Overdue</h2>
      {overdue.workItems.length === 0 &&
      overdue.commitments.length === 0 &&
      overdue.decisions.length === 0 ? (
        <EmptyState>Nothing is overdue.</EmptyState>
      ) : (
        <>
          {overdue.workItems.length > 0 && (
            <>
              <h3>Work items</h3>
              <ul>
                {overdue.workItems.map((item) => (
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
          {overdue.commitments.length > 0 && (
            <>
              <h3>Commitments</h3>
              <ul>
                {overdue.commitments.map((commitment) => (
                  <li key={commitment.commitmentId}>
                    {commitment.title || commitment.kind} · due{' '}
                    {formatDateTime(commitment.dueAt)}
                  </li>
                ))}
              </ul>
            </>
          )}
          {overdue.decisions.length > 0 && (
            <>
              <h3>Decisions</h3>
              <ul>
                {overdue.decisions.map((item) => (
                  <li key={item.decision.decisionId}>
                    <Link to="/operations/decisions">
                      {item.decision.prompt}
                    </Link>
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
  );
}

export function AtRiskSection({ atRisk }: { atRisk: AtRiskView }) {
  return (
    <section className="card" aria-labelledby="at-risk-heading">
      <h2 id="at-risk-heading">At risk</h2>
      <p className="muted small">
        {atRisk.timeZone} · as of {formatDateTime(atRisk.asOf)}
      </p>
      {atRisk.items.length === 0 ? (
        <EmptyState>No commitments are at risk.</EmptyState>
      ) : (
        <ul>
          {atRisk.items.map((item) => (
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
  );
}

export function BottlenecksSection({
  bottlenecks,
}: {
  bottlenecks: BottleneckView;
}) {
  return (
    <section className="card" aria-labelledby="bottlenecks-heading">
      <h2 id="bottlenecks-heading">Bottlenecks</h2>
      <p className="muted small">
        {bottlenecks.timeZone} · as of{' '}
        {formatDateTime(bottlenecks.asOf)}
      </p>
      <p>
        Open work {bottlenecks.openWorkItems} · overdue work{' '}
        {bottlenecks.overdueWorkItems} · upcoming due{' '}
        {bottlenecks.upcomingDueWorkItems} · overdue commitments{' '}
        {bottlenecks.overdueCommitments} · open decisions{' '}
        {bottlenecks.openDecisions} · oldest open{' '}
        {bottlenecks.oldestOpenAgeSeconds}s
      </p>
      {bottlenecks.queues.length === 0 ? (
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
              {bottlenecks.queues.map((queue) => (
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
  );
}
