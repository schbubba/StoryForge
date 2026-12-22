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
import { OperationsNav } from './operations/shared';

export function QueuesPage() {
  return (
    <SessionPermissionsBoundary>
      <QueuesContent />
    </SessionPermissionsBoundary>
  );
}

function QueuesContent() {
  const { can, permissions } = useSessionPermissions();
  const canRead = can('operations.read');
  const canCreate = can('operations.work.assign');
  const navigate = useNavigate();
  const { data, error, busy, reload } = useAsyncLoad(
    () => operationsApi.queues().then((response) => response.items),
    canRead,
  );
  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [formError, setFormError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);

  if (!canRead) {
    return (
      <>
        <PageHeader title="Queues" />
        <PermissionDenied>
          {permissionRequiredText('Viewing queues', 'operations.read', permissions) ??
            'Operations need the operations.read permission.'}
        </PermissionDenied>
      </>
    );
  }

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    setFormError(null);
    setSubmitting(true);
    try {
      const created = await operationsApi.createQueue({
        name: name.trim(),
        description: description.trim() || undefined,
      });
      setName('');
      setDescription('');
      navigate(`/operations/queues/${encodeURIComponent(created.queueId)}`);
    } catch (cause) {
      setFormError(
        cause instanceof Error ? cause.message : 'Could not create queue.',
      );
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <>
      <PageHeader title="Queues" description="Shared work queues." />
      <OperationsNav />
      {busy && !data && <LoadingState label="Loading queues…" />}
      {error && (
        <ErrorNotice error={error} title="Could not load queues" onRetry={reload} />
      )}
      {data && (
        <div className="operations-stack">
          <section className="card">
            {data.length === 0 ? (
              <EmptyState>No queues yet.</EmptyState>
            ) : (
              <div className="table-wrap">
                <table className="table">
                  <thead>
                    <tr>
                      <th>Queue</th>
                      <th>Status</th>
                      <th>Members</th>
                    </tr>
                  </thead>
                  <tbody>
                    {data.map((queue) => (
                      <tr key={queue.queueId}>
                        <td>
                          <Link
                            to={`/operations/queues/${encodeURIComponent(queue.queueId)}`}
                          >
                            {queue.name}
                          </Link>
                          {queue.description ? (
                            <p className="muted small">{queue.description}</p>
                          ) : null}
                        </td>
                        <td>
                          <span className="badge">{queue.status}</span>
                        </td>
                        <td>{queue.memberUserIds.length}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </section>
          {canCreate && (
            <section className="card">
              <h2>New queue</h2>
              <form className="operations-form" onSubmit={submit}>
                <label className="field">
                  <span>Name</span>
                  <input
                    value={name}
                    onChange={(event) => setName(event.target.value)}
                    required
                  />
                </label>
                <label className="field">
                  <span>Description (optional)</span>
                  <input
                    value={description}
                    onChange={(event) => setDescription(event.target.value)}
                  />
                </label>
                {formError && (
                  <ErrorNotice message={formError} title="Could not create queue" />
                )}
                <div className="actions">
                  <button className="primary" type="submit" disabled={submitting}>
                    {submitting ? 'Creating…' : 'Create queue'}
                  </button>
                </div>
              </form>
            </section>
          )}
        </div>
      )}
    </>
  );
}
