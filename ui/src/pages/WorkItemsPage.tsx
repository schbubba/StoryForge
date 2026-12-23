import { useState, type FormEvent } from 'react';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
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
import { OperationsNav, formatDateTime } from './operations/shared';

export function WorkItemsPage() {
  return (
    <SessionPermissionsBoundary>
      <WorkItemsContent />
    </SessionPermissionsBoundary>
  );
}

function WorkItemsContent() {
  const { can, permissions } = useSessionPermissions();
  const canRead = can('operations.read');
  const canWrite = can('operations.work.write');
  const navigate = useNavigate();
  const [searchParams] = useSearchParams();
  const initialView = searchParams.get('view');
  const [view, setView] = useState<'all' | 'overdue' | 'unclaimed'>(
    initialView === 'overdue' || initialView === 'unclaimed' ? initialView : 'all',
  );
  const [status, setStatus] = useState('');
  const load = () =>
    Promise.all([
      view === 'overdue'
        ? operationsApi
            .operationsOverdue()
            .then((overdue) => ({ items: overdue.workItems }))
        : operationsApi.workItems({ status: status || undefined }),
      operationsApi.queues(),
    ]).then(([items, queues]) => ({
      items:
        view === 'unclaimed'
          ? items.items.filter(
              (item) =>
                item.status === 'open' && !!item.queueId && !item.assigneeId,
            )
          : items.items,
      queues: queues.items,
    }));
  const { data, error, busy, reload } = useAsyncLoad(load, canRead);
  const [title, setTitle] = useState('');
  const [kind, setKind] = useState('task');
  const [priority, setPriority] = useState('normal');
  const [operationId, setOperationId] = useState('');
  const [queueId, setQueueId] = useState('');
  const [dueAt, setDueAt] = useState('');
  const [formError, setFormError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);

  if (!canRead) {
    return (
      <>
        <PageHeader title="Work items" />
        <PermissionDenied>
          {permissionRequiredText(
            'Viewing work items',
            'operations.read',
            permissions,
          ) ?? 'Operations need the operations.read permission.'}
        </PermissionDenied>
      </>
    );
  }

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    setFormError(null);
    let due: string | undefined;
    if (dueAt.trim()) {
      const parsed = new Date(dueAt.trim());
      if (Number.isNaN(parsed.getTime())) {
        setFormError('Due at must be an ISO 8601 date-time.');
        return;
      }
      due = parsed.toISOString();
    }
    setSubmitting(true);
    try {
      const created = await operationsApi.createWorkItem({
        title: title.trim(),
        kind: kind.trim() || 'task',
        priority: priority.trim() || 'normal',
        operationId: operationId.trim() || undefined,
        queueId: queueId || undefined,
        dueAt: due,
      });
      setTitle('');
      navigate(`/operations/work-items/${encodeURIComponent(created.workItemId)}`);
    } catch (cause) {
      setFormError(
        cause instanceof Error ? cause.message : 'Could not create work item.',
      );
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <>
      <PageHeader
        title="Work items"
        description="Queue work with due times, assignees and decisions."
      />
      <OperationsNav />
      <div className="operations-filters">
        <label className="field inline">
          <span>View</span>
          <select
            value={view}
            onChange={(event) => {
              setView(event.target.value as 'all' | 'overdue' | 'unclaimed');
              reload();
            }}
          >
            <option value="all">All work items</option>
            <option value="overdue">Overdue only</option>
            <option value="unclaimed">Unclaimed queue work</option>
          </select>
        </label>
        <label className="field inline">
          <span>Status</span>
          <select
            value={status}
            disabled={view !== 'all'}
            onChange={(event) => {
              setStatus(event.target.value);
              reload();
            }}
          >
            <option value="">Any status</option>
            <option value="open">open</option>
            <option value="in_progress">in_progress</option>
            <option value="blocked">blocked</option>
            <option value="waiting_for_decision">waiting_for_decision</option>
            <option value="done">done</option>
            <option value="cancelled">cancelled</option>
          </select>
        </label>
      </div>
      {busy && !data && <LoadingState label="Loading work items…" />}
      {error && (
        <ErrorNotice
          error={error}
          title="Could not load work items"
          onRetry={reload}
        />
      )}
      {data && (
        <div className="operations-stack">
          <section className="card">
            {data.items.length === 0 ? (
              <EmptyState>No work items match this view.</EmptyState>
            ) : (
              <div className="table-wrap">
                <table className="table">
                  <thead>
                    <tr>
                      <th>Work item</th>
                      <th>Status</th>
                      <th>Priority</th>
                      <th>Due</th>
                      <th>Assignee</th>
                      <th>Operation</th>
                      <th>Queue</th>
                    </tr>
                  </thead>
                  <tbody>
                    {data.items.map((item) => (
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
                        <td>{item.priority}</td>
                        <td>{formatDateTime(item.dueAt)}</td>
                        <td>
                          {item.assigneeType
                            ? `${item.assigneeType}: ${item.assigneeId ?? ''}`
                            : 'Unassigned'}
                        </td>
                        <td>
                          {item.operationId ? (
                            <Link
                              to={`/operations/${encodeURIComponent(item.operationId)}`}
                            >
                              {item.operationId}
                            </Link>
                          ) : (
                            '—'
                          )}
                        </td>
                        <td>
                          {item.queueId ? (
                            <Link
                              to={`/operations/queues/${encodeURIComponent(item.queueId)}`}
                            >
                              {item.queueId}
                            </Link>
                          ) : (
                            '—'
                          )}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </section>

          {canWrite ? (
            <section className="card">
              <h2>New work item</h2>
              <form className="operations-form" onSubmit={submit}>
                <label className="field">
                  <span>Title</span>
                  <input
                    value={title}
                    onChange={(event) => setTitle(event.target.value)}
                    required
                  />
                </label>
                <label className="field">
                  <span>Kind</span>
                  <input
                    value={kind}
                    onChange={(event) => setKind(event.target.value)}
                  />
                </label>
                <label className="field">
                  <span>Priority</span>
                  <select
                    value={priority}
                    onChange={(event) => setPriority(event.target.value)}
                  >
                    <option value="low">low</option>
                    <option value="normal">normal</option>
                    <option value="high">high</option>
                    <option value="urgent">urgent</option>
                  </select>
                </label>
                <label className="field">
                  <span>Operation ID (optional)</span>
                  <input
                    value={operationId}
                    onChange={(event) => setOperationId(event.target.value)}
                  />
                </label>
                <label className="field">
                  <span>Queue (optional)</span>
                  <select
                    value={queueId}
                    onChange={(event) => setQueueId(event.target.value)}
                  >
                    <option value="">No queue</option>
                    {data.queues.map((queue) => (
                      <option key={queue.queueId} value={queue.queueId}>
                        {queue.name}
                      </option>
                    ))}
                  </select>
                </label>
                <label className="field">
                  <span>Due at (ISO 8601, optional)</span>
                  <input
                    value={dueAt}
                    placeholder="2026-12-23T10:00:00Z"
                    onChange={(event) => setDueAt(event.target.value)}
                  />
                </label>
                {formError && (
                  <ErrorNotice message={formError} title="Could not create work item" />
                )}
                <div className="actions">
                  <button className="primary" type="submit" disabled={submitting}>
                    {submitting ? 'Creating…' : 'Create work item'}
                  </button>
                </div>
              </form>
            </section>
          ) : (
            <p className="muted small">
              Creating work items needs the operations.work.write permission.
            </p>
          )}
        </div>
      )}
    </>
  );
}
