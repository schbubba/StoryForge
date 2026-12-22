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
import { OperationsNav, formatDateTime } from './operations/shared';

export function QueueDetailPage() {
  const { queueId = '' } = useParams();
  return (
    <SessionPermissionsBoundary>
      <QueueDetailContent key={queueId} queueId={queueId} />
    </SessionPermissionsBoundary>
  );
}

function QueueDetailContent({ queueId }: { queueId: string }) {
  const { can, permissions } = useSessionPermissions();
  const canRead = can('operations.read');
  const { data, error, busy, reload } = useAsyncLoad(
    () =>
      Promise.all([
        operationsApi.queue(queueId),
        operationsApi.workItems({ queueId }),
      ]).then(([queue, items]) => ({ queue, items: items.items })),
    canRead,
  );

  if (!canRead) {
    return (
      <>
        <PageHeader title="Queue" />
        <PermissionDenied>
          {permissionRequiredText('Viewing a queue', 'operations.read', permissions) ??
            'Operations need the operations.read permission.'}
        </PermissionDenied>
      </>
    );
  }

  return (
    <>
      <PageHeader
        title={data?.queue.name ?? 'Queue'}
        back={{ to: '/operations/queues', label: 'Queues' }}
      />
      <OperationsNav />
      {busy && !data && <LoadingState label="Loading queue…" />}
      {error && (
        <ErrorNotice error={error} title="Could not load queue" onRetry={reload} />
      )}
      {data && (
        <div className="operations-stack">
          <section className="card">
            <p>
              Status: <span className="badge">{data.queue.status}</span> ·
              Members: {data.queue.memberUserIds.length}
            </p>
            {data.queue.description && <p>{data.queue.description}</p>}
          </section>
          <section className="card">
            <h2>Queue work items</h2>
            {data.items.length === 0 ? (
              <EmptyState>No work items are in this queue.</EmptyState>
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
                        <td>{formatDateTime(item.dueAt)}</td>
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
