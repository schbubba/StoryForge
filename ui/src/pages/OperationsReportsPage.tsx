import { useState, type FormEvent } from 'react';
import { operationsApi } from '../api/operationsApi';
import type {
  ExportDataset,
  ExportFormat,
  OperationsCounts,
  SavedView,
  SavedViewType,
} from '../api/operationsApi';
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
  formatDateTime,
  parseJsonObject,
} from './operations/shared';

const countRows: Array<{ key: keyof OperationsCounts; label: string }> = [
  { key: 'dueToday', label: 'Due today' },
  { key: 'overdueWorkItems', label: 'Overdue work items' },
  { key: 'openWorkItems', label: 'Open work items' },
  { key: 'atRiskCommitments', label: 'At-risk commitments' },
  { key: 'breachedCommitments', label: 'Breached commitments' },
  { key: 'waitingDecisions', label: 'Waiting decisions' },
  { key: 'failedRuleRuns', label: 'Failed rule runs' },
  { key: 'failedIntegrationActions', label: 'Failed outbox actions' },
  { key: 'reservationConflicts', label: 'Reservation conflicts' },
  { key: 'unclaimedQueueWork', label: 'Unclaimed queue work' },
  { key: 'failedLinkedRuns', label: 'Failed linked runs' },
];

const viewTypes: SavedViewType[] = [
  'today',
  'overdue',
  'work_items',
  'queues',
  'operations',
  'commitments',
  'resources',
  'reservations',
  'events',
];

const datasets: ExportDataset[] = [
  'operations',
  'work_items',
  'commitments',
  'reservations',
  'resources',
  'events',
];

function downloadText(filename: string, text: string, mediaType: string) {
  if (
    typeof document === 'undefined' ||
    typeof URL === 'undefined' ||
    typeof URL.createObjectURL !== 'function'
  ) {
    return;
  }
  const blob = new Blob([text], { type: mediaType });
  const href = URL.createObjectURL(blob);
  const anchor = document.createElement('a');
  anchor.href = href;
  anchor.download = filename;
  anchor.click();
  URL.revokeObjectURL(href);
}

export function OperationsReportsPage() {
  return (
    <SessionPermissionsBoundary>
      <OperationsReportsContent />
    </SessionPermissionsBoundary>
  );
}

function OperationsReportsContent() {
  const { can, permissions, identity } = useSessionPermissions();
  const canRead = can('operations.read');
  const load = () =>
    Promise.all([
      operationsApi.reportSummary(),
      operationsApi.savedViews(),
    ]).then(([report, views]) => ({ report, views: views.items }));
  const { data, error, busy, reload } = useAsyncLoad(load, canRead);

  const [viewName, setViewName] = useState('');
  const [viewType, setViewType] = useState<SavedViewType>('work_items');
  const [shared, setShared] = useState(false);
  const [filtersText, setFiltersText] = useState('{}');
  const [viewError, setViewError] = useState<string | null>(null);
  const [viewBusy, setViewBusy] = useState(false);
  const [deleteBusyId, setDeleteBusyId] = useState<string | null>(null);

  const [dataset, setDataset] = useState<ExportDataset>('operations');
  const [format, setFormat] = useState<ExportFormat>('json');
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [limit, setLimit] = useState('1000');
  const [exportError, setExportError] = useState<string | null>(null);
  const [exportBusy, setExportBusy] = useState(false);
  const [exportStatus, setExportStatus] = useState<string | null>(null);
  const [exportPreview, setExportPreview] = useState<string | null>(null);

  if (!canRead) {
    return (
      <>
        <PageHeader title="Operations reports" />
        <PermissionDenied>
          {permissionRequiredText(
            'Viewing operations reports',
            'operations.read',
            permissions,
          ) ?? 'Operations need the operations.read permission.'}
        </PermissionDenied>
      </>
    );
  }

  const createView = async (event: FormEvent) => {
    event.preventDefault();
    setViewError(null);
    let filters: Record<string, unknown>;
    try {
      filters = parseJsonObject(filtersText);
    } catch (cause) {
      setViewError(
        cause instanceof Error ? cause.message : 'Filters must be valid JSON.',
      );
      return;
    }
    setViewBusy(true);
    try {
      await operationsApi.createSavedView({
        name: viewName.trim(),
        viewType,
        filters,
        display: {},
        shared,
      });
      setViewName('');
      setFiltersText('{}');
      setShared(false);
      reload();
    } catch (cause) {
      setViewError(
        cause instanceof Error ? cause.message : 'Could not save the view.',
      );
    } finally {
      setViewBusy(false);
    }
  };

  const deleteView = async (view: SavedView) => {
    setViewError(null);
    setDeleteBusyId(view.viewId);
    try {
      await operationsApi.deleteSavedView(view.viewId);
      reload();
    } catch (cause) {
      setViewError(
        cause instanceof Error ? cause.message : 'Could not delete the view.',
      );
    } finally {
      setDeleteBusyId(null);
    }
  };

  const runExport = async (event: FormEvent) => {
    event.preventDefault();
    setExportError(null);
    setExportStatus(null);
    setExportPreview(null);
    const numericLimit = Number(limit);
    if (!Number.isInteger(numericLimit) || numericLimit < 1) {
      setExportError('Limit must be a positive whole number.');
      return;
    }
    setExportBusy(true);
    try {
      const result = await operationsApi.exportOperations({
        dataset,
        format,
        from: from.trim() || undefined,
        to: to.trim() || undefined,
        limit: numericLimit,
      });
      if (typeof result === 'string') {
        downloadText(`operations-${dataset}.csv`, result, 'text/csv');
        setExportStatus(
          `Export ready: ${dataset} (${format.toUpperCase()}).`,
        );
        setExportPreview(result);
      } else {
        const text = JSON.stringify(result, null, 2);
        downloadText(
          `operations-${dataset}.json`,
          text,
          'application/json',
        );
        setExportStatus(
          `Export ready: ${result.dataset} (${result.format.toUpperCase()}), ` +
            `${result.rows.length} row${result.rows.length === 1 ? '' : 's'}` +
            `${result.truncated ? ', truncated to the limit' : ''}.`,
        );
        setExportPreview(text);
      }
    } catch (cause) {
      setExportError(
        cause instanceof Error ? cause.message : 'Could not export operations data.',
      );
    } finally {
      setExportBusy(false);
    }
  };

  return (
    <>
      <PageHeader
        title="Operations reports"
        description="Current-state summaries, reusable saved views and bounded exports."
      />
      <OperationsNav />

      {busy && !data && <LoadingState label="Loading operations reports…" />}
      {error && (
        <ErrorNotice
          error={error}
          title="Could not load operations reports"
          onRetry={reload}
        />
      )}

      {data && (
        <div className="operations-stack">
          <section className="card" aria-labelledby="report-summary-heading">
            <h2 id="report-summary-heading">Summary report</h2>
            <p className="muted small">
              {data.report.timeZone} · as of {formatDateTime(data.report.asOf)}
            </p>
            <div className="table-wrap">
              <table className="table">
                <caption>Current operations counts</caption>
                <thead>
                  <tr>
                    <th scope="col">Measure</th>
                    <th scope="col">Count</th>
                  </tr>
                </thead>
                <tbody>
                  {countRows.map((row) => (
                    <tr key={row.key}>
                      <th scope="row">{row.label}</th>
                      <td>{data.report.counts[row.key]}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>

            <h3>Aging</h3>
            {data.report.aging.length === 0 ? (
              <EmptyState>No open work aging data.</EmptyState>
            ) : (
              <div className="table-wrap">
                <table className="table">
                  <caption>Open and overdue work by age</caption>
                  <thead>
                    <tr>
                      <th scope="col">Age bucket</th>
                      <th scope="col">Open work</th>
                      <th scope="col">Overdue work</th>
                    </tr>
                  </thead>
                  <tbody>
                    {data.report.aging.map((row) => (
                      <tr key={row.bucket}>
                        <th scope="row">{row.bucket}</th>
                        <td>{row.openWorkItems}</td>
                        <td>{row.overdueWorkItems}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}

            <h3>By queue</h3>
            {data.report.byQueue.length === 0 ? (
              <EmptyState>No queue work is open.</EmptyState>
            ) : (
              <div className="table-wrap">
                <table className="table">
                  <caption>Open and overdue work by queue</caption>
                  <thead>
                    <tr>
                      <th scope="col">Queue</th>
                      <th scope="col">Open work</th>
                      <th scope="col">Overdue work</th>
                      <th scope="col">Waiting decisions</th>
                    </tr>
                  </thead>
                  <tbody>
                    {data.report.byQueue.map((row) => (
                      <tr key={row.queueId}>
                        <th scope="row">{row.name}</th>
                        <td>{row.openWorkItems}</td>
                        <td>{row.overdueWorkItems}</td>
                        <td>{row.waitingDecisions}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </section>

          <section className="card" aria-labelledby="saved-views-heading">
            <h2 id="saved-views-heading">Saved views</h2>
            <p className="muted small">
              Saved views store filters and display settings only. They never
              grant access.
            </p>
            {data.views.length === 0 ? (
              <EmptyState>No saved views yet.</EmptyState>
            ) : (
              <ul className="operations-list">
                {data.views.map((view) => {
                  const isOwner =
                    identity?.userId != null &&
                    view.ownerUserId === identity.userId;
                  return (
                    <li key={view.viewId}>
                      <p>
                        <strong>{view.name}</strong> ·{' '}
                        <span className="badge">{view.viewType}</span>
                        {view.shared ? ' · shared' : ' · private'}
                      </p>
                      <p className="small">
                        Owner {view.ownerUserId} · updated{' '}
                        {formatDateTime(view.updatedAt)}
                      </p>
                      {isOwner && (
                        <button
                          type="button"
                          onClick={() => void deleteView(view)}
                          disabled={deleteBusyId === view.viewId}
                        >
                          {deleteBusyId === view.viewId
                            ? 'Deleting…'
                            : `Delete ${view.name}`}
                        </button>
                      )}
                    </li>
                  );
                })}
              </ul>
            )}
            <form className="operations-form" onSubmit={createView}>
              <h3>New saved view</h3>
              <label className="field">
                <span>Name</span>
                <input
                  value={viewName}
                  onChange={(event) => setViewName(event.target.value)}
                  required
                />
              </label>
              <label className="field">
                <span>View type</span>
                <select
                  value={viewType}
                  onChange={(event) =>
                    setViewType(event.target.value as SavedViewType)
                  }
                >
                  {viewTypes.map((type) => (
                    <option key={type} value={type}>
                      {type}
                    </option>
                  ))}
                </select>
              </label>
              <label className="field">
                <span>Filters (JSON)</span>
                <textarea
                  rows={2}
                  value={filtersText}
                  onChange={(event) => setFiltersText(event.target.value)}
                />
              </label>
              <label className="field inline">
                <input
                  type="checkbox"
                  checked={shared}
                  onChange={(event) => setShared(event.target.checked)}
                />
                <span>Share with this organization</span>
              </label>
              {viewError && (
                <ErrorNotice message={viewError} title="Saved view error" />
              )}
              <div className="actions">
                <button className="primary" type="submit" disabled={viewBusy}>
                  {viewBusy ? 'Saving…' : 'Save view'}
                </button>
              </div>
            </form>
          </section>

          <section className="card" aria-labelledby="export-heading">
            <h2 id="export-heading">Export data</h2>
            <p className="muted small">
              Exports omit personal fields and record the export in the audit
              trail. Results are bounded by the row limit.
            </p>
            <form className="operations-form" onSubmit={runExport}>
              <label className="field">
                <span>Dataset</span>
                <select
                  value={dataset}
                  onChange={(event) =>
                    setDataset(event.target.value as ExportDataset)
                  }
                >
                  {datasets.map((value) => (
                    <option key={value} value={value}>
                      {value}
                    </option>
                  ))}
                </select>
              </label>
              <label className="field">
                <span>Format</span>
                <select
                  value={format}
                  onChange={(event) =>
                    setFormat(event.target.value as ExportFormat)
                  }
                >
                  <option value="json">json</option>
                  <option value="csv">csv</option>
                </select>
              </label>
              <label className="field">
                <span>From (optional)</span>
                <input
                  value={from}
                  onChange={(event) => setFrom(event.target.value)}
                  placeholder="2026-12-01T00:00:00Z"
                />
              </label>
              <label className="field">
                <span>To (optional)</span>
                <input
                  value={to}
                  onChange={(event) => setTo(event.target.value)}
                  placeholder="2026-12-31T23:59:59Z"
                />
              </label>
              <label className="field">
                <span>Row limit</span>
                <input
                  type="number"
                  min={1}
                  max={5000}
                  value={limit}
                  onChange={(event) => setLimit(event.target.value)}
                />
              </label>
              {exportError && (
                <ErrorNotice message={exportError} title="Export error" />
              )}
              <div className="actions">
                <button className="primary" type="submit" disabled={exportBusy}>
                  {exportBusy ? 'Exporting…' : 'Export'}
                </button>
              </div>
            </form>
            {exportStatus && (
              <p role="status" aria-live="polite">
                {exportStatus}
              </p>
            )}
            {exportPreview && (
              <pre aria-label="Export preview">{exportPreview}</pre>
            )}
          </section>
        </div>
      )}
    </>
  );
}
