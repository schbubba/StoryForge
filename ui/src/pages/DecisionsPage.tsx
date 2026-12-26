import { useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { operationsApi } from '../api/operationsApi';
import {
  EmptyState,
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
import { OperationsNav, formatDateTime } from './operations/shared';
import { RecordDecisionForm } from './operations/RecordDecisionForm';

export function DecisionsPage() {
  return (
    <SessionPermissionsBoundary>
      <DecisionsContent />
    </SessionPermissionsBoundary>
  );
}

function DecisionsContent() {
  const { can, permissions } = useSessionPermissions();
  const canRead = can('operations.read');
  const canDecide = can('operations.decision.review');
  const [status, setStatus] = useState('open');
  const [searchParams] = useSearchParams();
  const selectedDecisionId = searchParams.get('decision') ?? '';
  const { data, error, busy, reload } = useAsyncLoad(
    () =>
      operationsApi
        .operationDecisions({ status: status || undefined })
        .then((response) => response.items),
    canRead,
  );
  useDeepLinkFocus(
    selectedDecisionId ? `decision-${selectedDecisionId}` : null,
    Boolean(data),
  );

  if (!canRead) {
    return (
      <>
        <PageHeader title="Decisions" />
        <PermissionDenied>
          {permissionRequiredText('Viewing decisions', 'operations.read', permissions) ??
            'Operations need the operations.read permission.'}
        </PermissionDenied>
      </>
    );
  }

  return (
    <>
      <PageHeader
        title="Decision inbox"
        description="Standalone human decisions across operations and work items."
      />
      <OperationsNav />
      <div className="operations-filters">
        <label className="field inline">
          <span>Status</span>
          <select
            value={status}
            onChange={(event) => {
              setStatus(event.target.value);
              reload();
            }}
          >
            <option value="open">open</option>
            <option value="recorded">recorded</option>
            <option value="">All</option>
          </select>
        </label>
      </div>
      {busy && !data && <LoadingState label="Loading decisions…" />}
      {error && (
        <ErrorNotice
          error={error}
          title="Could not load decisions"
          onRetry={reload}
        />
      )}
      {data && (
        <section className="card">
          {data.length === 0 ? (
            <EmptyState>No decisions match this filter.</EmptyState>
          ) : (
            <ul className="operations-list">
              {data.map((item) => (
                <li
                  key={item.decision.decisionId}
                  id={`decision-${item.decision.decisionId}`}
                  tabIndex={
                    selectedDecisionId === item.decision.decisionId ? -1 : undefined
                  }
                  aria-current={
                    selectedDecisionId === item.decision.decisionId
                      ? 'true'
                      : undefined
                  }
                >
                  <p>
                    <strong>{item.decision.prompt}</strong> ·{' '}
                    <span className="badge">{item.decision.status}</span>
                    {item.decision.outcome ? ` · ${item.decision.outcome}` : ''}
                    {item.decision.dueAt
                      ? ` · due ${formatDateTime(item.decision.dueAt)}`
                      : ''}
                  </p>
                  <p className="small">
                    Work item:{' '}
                    <Link
                      to={`/operations/work-items/${encodeURIComponent(item.decision.workItemId)}`}
                    >
                      {item.workItemTitle}
                    </Link>{' '}
                    ({item.workItemStatus})
                    {item.decision.note ? ` · ${item.decision.note}` : ''}
                  </p>
                  {item.decision.status === 'open' && canDecide && (
                    <RecordDecisionForm
                      workItemId={item.decision.workItemId}
                      decisionId={item.decision.decisionId}
                      onRecorded={reload}
                    />
                  )}
                </li>
              ))}
            </ul>
          )}
          {!canDecide && (
            <p className="muted small">
              Recording decisions needs the operations.decision.review
              permission.
            </p>
          )}
        </section>
      )}
    </>
  );
}
