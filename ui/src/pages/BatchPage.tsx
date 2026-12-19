import { useEffect, useRef, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import { api, type BatchDetail } from '../api/client';
import { ConfirmDialog } from '../components/ConfirmDialog';
import {
  BusyButton,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  errorState,
  type ErrorState,
} from '../components/Feedback';
import { PageHeader } from '../components/PageHeader';
import { StatusBadge } from '../components/StatusBadge';
import { when } from '../lib/format';
import { batchCanCancel, batchIsActive } from '../lib/runs';
import { hasPermission, permissionRequiredText } from '../lib/permissions';

export function BatchPage() {
  const { batchId = '' } = useParams();
  return <BatchPageContent key={batchId} batchId={batchId} />;
}

function BatchPageContent({ batchId }: { batchId: string }) {
  const [batch, setBatch] = useState<BatchDetail | null>(null);
  const [loadError, setLoadError] = useState<ErrorState | null>(null);
  const [actionError, setActionError] = useState<ErrorState | null>(null);
  const [busy, setBusy] = useState(false);
  const [retrying, setRetrying] = useState(false);
  const [confirmCancel, setConfirmCancel] = useState(false);
  const [scopes, setScopes] = useState<string[] | null>(null);
  const [permissions, setPermissions] = useState<string[] | null>(null);
  const alive = useRef(true);
  const loadRequest = useRef(0);
  const actionRequest = useRef(0);

  useEffect(() => {
    alive.current = true;
    api
      .me()
      .then((identity) => {
        if (alive.current) {
          setScopes(Array.isArray(identity.scopes) ? identity.scopes : null);
          setPermissions(
            Array.isArray(identity.permissions) ? identity.permissions : null,
          );
        }
      })
      .catch(() => {
        // Keep controls available when the session cannot be read.
      });
    return () => {
      alive.current = false;
      loadRequest.current += 1;
      actionRequest.current += 1;
    };
  }, []);

  const load = async (manual = false) => {
    if (!batchId || !alive.current) {
      return;
    }
    const request = ++loadRequest.current;
    if (manual) {
      setRetrying(true);
    }
    try {
      const next = await api.getBatch(batchId);
      if (!alive.current || request !== loadRequest.current) {
        return;
      }
      setBatch(next);
      setLoadError(null);
    } catch (cause) {
      if (alive.current && request === loadRequest.current) {
        setLoadError(errorState(cause, () => void load(true)));
      }
    } finally {
      if (alive.current && request === loadRequest.current) {
        setRetrying(false);
      }
    }
  };

  useEffect(() => {
    if (!batchId) {
      return;
    }
    void load(false);
    if (!batch || batchIsActive(batch.status)) {
      const timer = setInterval(() => void load(false), 2000);
      return () => clearInterval(timer);
    }
    return undefined;
  }, [batchId, batch?.status]);

  const canRun =
    scopes === null ||
    hasPermission(permissions, scopes, 'workflow.execute', 'run');
  const active = batch ? batchIsActive(batch.status) : false;
  const canCancel = batch ? batchCanCancel(batch.status) : false;

  const cancel = async () => {
    if (!batchId || !alive.current) {
      return;
    }
    const request = ++actionRequest.current;
    setBusy(true);
    setActionError(null);
    try {
      const next = await api.cancelBatch(batchId);
      if (!alive.current || request !== actionRequest.current) {
        return;
      }
      setBatch(next);
      setConfirmCancel(false);
      void load(false);
    } catch (cause) {
      if (alive.current && request === actionRequest.current) {
        setActionError(errorState(cause));
        setConfirmCancel(false);
        void load(false);
      }
    } finally {
      if (alive.current && request === actionRequest.current) {
        setBusy(false);
      }
    }
  };

  if (!batch && loadError === null) {
    return (
      <section className="page">
        <PageHeader title="Batch" back={{ to: '/batches', label: 'Batches' }} />
        <LoadingState label="Loading batch…" />
      </section>
    );
  }

  if (!batch) {
    return (
      <section className="page">
        <PageHeader title="Batch not loaded" back={{ to: '/batches', label: 'Batches' }} />
        <ErrorNotice
          error={loadError}
          retryBusy={retrying}
          retryBusyLabel="Retrying…"
        />
      </section>
    );
  }

  return (
    <section className="page">
      <PageHeader
        back={{ to: '/batches', label: 'Batches' }}
        title={<span className="mono">{batch.batchId}</span>}
        description={
          <>
            {batch.workflowId}@{batch.workflowVersion} · created{' '}
            {when(batch.createdAt)}
          </>
        }
        actions={
          <>
            {canRun && <Link to="/batches?create=1">Start batch</Link>}
            <StatusBadge status={batch.status} />
            {canCancel && canRun && (
              <BusyButton
                className="danger"
                busy={busy}
                onClick={() => setConfirmCancel(true)}
              >
                Cancel batch
              </BusyButton>
            )}
          </>
        }
      />

      {actionError !== null && <ErrorNotice error={actionError} />}
      {loadError !== null && (
        <ErrorNotice
          error={loadError}
          retryBusy={retrying}
          retryBusyLabel="Retrying…"
        />
      )}

      <ConfirmDialog
        open={confirmCancel}
        title="Cancel this batch?"
        confirmLabel="Yes, cancel batch"
        busyLabel="Cancelling…"
        danger
        busy={busy}
        onConfirm={() => void cancel()}
        onCancel={() => setConfirmCancel(false)}
      >
        This cancels child runs that are still queued. A child run that already
        runs is not cancelled.
      </ConfirmDialog>

      <section className="card" aria-label="Batch details">
        <h2>Batch details</h2>
        <dl className="facts">
          <dt>Status</dt>
          <dd>
            <StatusBadge status={batch.status} />
            {active && <span className="tag active-tag">Active</span>}
          </dd>
          <dt>Workflow</dt>
          <dd>
            {batch.workflowId}@{batch.workflowVersion}
          </dd>
          <dt>Project</dt>
          <dd>
            <Link to={`/projects/${encodeURIComponent(batch.projectId)}`}>
              {batch.projectId}
            </Link>
          </dd>
          <dt>Created</dt>
          <dd>{when(batch.createdAt)}</dd>
          <dt>Children</dt>
          <dd>{batch.runs.length}</dd>
        </dl>
      </section>

      <section className="card recovery" aria-label="Batch controls" aria-busy={busy}>
        <h2>Batch controls</h2>
        {!canCancel ? (
          <p className="muted">
            This batch has finished. No cancel action is available.
          </p>
        ) : !canRun ? (
          <PermissionDenied>
            {permissionRequiredText(
              'Cancelling a batch',
              'workflow.execute',
              permissions,
            ) ?? (
              <>
                Cancelling a batch needs the run scope. This session has:{' '}
                {scopes?.join(', ') ?? 'unknown scopes'}.
              </>
            )}
          </PermissionDenied>
        ) : (
          <p className="muted">
            Cancel stops child runs that are still queued. A child run that
            already runs is not cancelled.
          </p>
        )}
      </section>

      <section className="card" aria-label="Child runs">
        <h2>Child runs</h2>
        {batch.runs.length === 0 ? (
          <p className="muted">This batch has no child runs.</p>
        ) : (
          <div
            className="table-wrap"
            role="region"
            aria-label="Child runs table"
            tabIndex={0}
          >
            <table className="table">
              <thead>
                <tr>
                  <th>Status</th>
                  <th>Run</th>
                </tr>
              </thead>
              <tbody>
                {batch.runs.map((child) => (
                  <tr key={child.runId}>
                    <td>
                      <StatusBadge status={child.status} />
                    </td>
                    <td>
                      <Link to={`/runs/${encodeURIComponent(child.runId)}`}>
                        {child.runId}
                      </Link>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>
    </section>
  );
}
