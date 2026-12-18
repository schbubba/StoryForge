import {
  Fragment,
  useEffect,
  useId,
  useMemo,
  useRef,
  useState,
  type ChangeEvent,
  type FormEvent,
  type ReactNode,
} from 'react';
import { Link } from 'react-router-dom';
import {
  api,
  type DiagnosticOccurrence,
} from '../api/client';
import {
  DIAGNOSTIC_BOUNDARIES,
  DIAGNOSTIC_CATEGORIES,
  DIAGNOSTIC_SEVERITIES,
  DIAGNOSTIC_TIME_RANGES,
  diagnosticLinks,
  diagnosticSince,
  groupOccurrencesByFingerprint,
  isDebugSeverity,
  isVisibleOccurrence,
  safeDetailEntries,
  severityLabel,
  severityTone,
  type DiagnosticTimeRange,
} from '../lib/diagnostics';
import { oneLine, when } from '../lib/format';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
  errorState,
  messageError,
  type ErrorState,
} from './Feedback';

interface Filters {
  range: DiagnosticTimeRange;
  severity: string;
  category: string;
  boundary: string;
  workflow: string;
  run: string;
  step: string;
  provider: string;
  integration: string;
  fingerprint: string;
}

const INITIAL_FILTERS: Filters = {
  range: '24h',
  severity: '',
  category: '',
  boundary: '',
  workflow: '',
  run: '',
  step: '',
  provider: '',
  integration: '',
  fingerprint: '',
};

const PAGE_LIMIT = 50;

export function DiagnosticOccurrencesPanel() {
  const idPrefix = useId();
  const alive = useRef(true);
  const listRequest = useRef(0);
  const detailRequest = useRef(0);
  const [draft, setDraft] = useState<Filters>(INITIAL_FILTERS);
  const [applied, setApplied] = useState<Filters>(INITIAL_FILTERS);
  const [items, setItems] = useState<DiagnosticOccurrence[] | null>(null);
  const [total, setTotal] = useState(0);
  const [offset, setOffset] = useState(0);
  const [runtimeUnavailable, setRuntimeUnavailable] = useState(false);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<ErrorState | null>(null);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [detail, setDetail] = useState<DiagnosticOccurrence | null>(null);
  const [detailLoading, setDetailLoading] = useState(false);
  const [detailError, setDetailError] = useState<ErrorState | null>(null);

  const groups = useMemo(
    () => groupOccurrencesByFingerprint(items ?? []),
    [items],
  );

  const closeDetail = () => {
    detailRequest.current += 1;
    setSelectedId(null);
    setDetail(null);
    setDetailError(null);
    setDetailLoading(false);
  };

  const load = async (filters: Filters, nextOffset: number) => {
    if (!alive.current) {
      return;
    }
    const request = ++listRequest.current;
    setLoading(true);
    setError(null);
    closeDetail();
    try {
      const page = await api.listDiagnosticOccurrences({
        since: diagnosticSince(filters.range),
        severity: filters.severity,
        category: filters.category,
        boundary: filters.boundary,
        workflow: filters.workflow,
        run: filters.run,
        step: filters.step,
        provider: filters.provider,
        integration: filters.integration,
        fingerprint: filters.fingerprint,
        limit: PAGE_LIMIT,
        offset: nextOffset,
      });
      if (!alive.current || request !== listRequest.current) {
        return;
      }
      const rawItems = Array.isArray(page?.items) ? page.items : [];
      const visible = rawItems.filter(isVisibleOccurrence);
      setItems(visible);
      setTotal(
        typeof page?.total === 'number' && Number.isFinite(page.total)
          ? page.total
          : visible.length,
      );
      setOffset(
        typeof page?.offset === 'number' && Number.isFinite(page.offset)
          ? page.offset
          : nextOffset,
      );
      setRuntimeUnavailable(page?.runtimeUnavailable === true);
    } catch (cause) {
      if (alive.current && request === listRequest.current) {
        setError(errorState(cause, () => void load(filters, nextOffset)));
      }
    } finally {
      if (alive.current && request === listRequest.current) {
        setLoading(false);
      }
    }
  };

  useEffect(() => {
    alive.current = true;
    void load(INITIAL_FILTERS, 0);
    return () => {
      alive.current = false;
      listRequest.current += 1;
      detailRequest.current += 1;
    };
    // Initial load only; later loads use the current applied filters.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const openDetail = async (occurrenceId: string) => {
    if (!alive.current) {
      return;
    }
    const request = ++detailRequest.current;
    setSelectedId(occurrenceId);
    setDetail(null);
    setDetailError(null);
    setDetailLoading(true);
    try {
      const response = await api.getDiagnosticOccurrence(occurrenceId);
      if (!alive.current || request !== detailRequest.current) {
        return;
      }
      const record = ((response as unknown as { occurrence?: DiagnosticOccurrence })
        .occurrence ?? response) as DiagnosticOccurrence;
      if (
        !record ||
        typeof record !== 'object' ||
        isDebugSeverity(record.severity)
      ) {
        setDetailError(
          messageError('Debug records are not shown in this view.'),
        );
        return;
      }
      setDetail(record);
    } catch (cause) {
      if (alive.current && request === detailRequest.current) {
        setDetailError(
          errorState(cause, () => void openDetail(occurrenceId)),
        );
      }
    } finally {
      if (alive.current && request === detailRequest.current) {
        setDetailLoading(false);
      }
    }
  };

  const applyFilters = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    const next = { ...draft };
    setApplied(next);
    setOffset(0);
    void load(next, 0);
  };

  const resetFilters = () => {
    setDraft(INITIAL_FILTERS);
    setApplied(INITIAL_FILTERS);
    setOffset(0);
    void load(INITIAL_FILTERS, 0);
  };

  const refresh = () => {
    void load(applied, offset);
  };

  const updateDraft = (key: keyof Filters) => (
    event: ChangeEvent<HTMLInputElement | HTMLSelectElement>,
  ) => {
    setDraft((current) => ({ ...current, [key]: event.target.value }));
  };

  const pageItems = items ?? [];
  const hasPrevious = offset > 0;
  const hasNext = offset + pageItems.length < total;
  const showingFrom = total === 0 ? 0 : pageItems.length === 0 ? 0 : offset + 1;
  const showingTo = offset + pageItems.length;

  const detailFacts: Array<{ label: string; value: ReactNode }> = [];
  if (detail) {
    const links = diagnosticLinks(detail);
    const details = safeDetailEntries(detail.details);
    detailFacts.push(
      {
        label: 'Occurrence ID',
        value: <code>{detail.occurrenceId}</code>,
      },
      { label: 'Time', value: when(detail.timestamp) },
      {
        label: 'Severity',
        value: severityLabel(detail.severity),
      },
      {
        label: 'Code',
        value: <code>{detail.code}</code>,
      },
      { label: 'Category', value: detail.category },
      { label: 'Boundary', value: detail.sourceBoundary },
      {
        label: 'Operation',
        value: <code>{detail.operation}</code>,
      },
      { label: 'Message', value: oneLine(detail.message) },
    );
    if (detail.runId) {
      detailFacts.push({
        label: 'Run',
        value: links.runPath ? (
          <Link to={links.runPath}>{detail.runId}</Link>
        ) : (
          detail.runId
        ),
      });
    }
    if (detail.stepId) {
      detailFacts.push({
        label: 'Step',
        value: links.stepPath ? (
          <Link to={links.stepPath}>{detail.stepId}</Link>
        ) : (
          detail.stepId
        ),
      });
    }
    if (typeof detail.attempt === 'number') {
      detailFacts.push({ label: 'Attempt', value: String(detail.attempt) });
    }
    if (detail.workflowId) {
      detailFacts.push({
        label: 'Workflow',
        value: detail.workflowVersion
          ? `${detail.workflowId}@${detail.workflowVersion}`
          : detail.workflowId,
      });
    }
    if (detail.projectId) {
      detailFacts.push({ label: 'Project', value: detail.projectId });
    }
    if (detail.providerId) {
      detailFacts.push({ label: 'Provider', value: detail.providerId });
    }
    if (detail.modelId) {
      detailFacts.push({ label: 'Model', value: detail.modelId });
    }
    if (detail.integrationId) {
      detailFacts.push({ label: 'Integration', value: detail.integrationId });
    }
    if (detail.connectionId) {
      detailFacts.push({ label: 'Connection', value: detail.connectionId });
    }
    if (detail.traceId) {
      detailFacts.push({
        label: 'Trace ID',
        value: <code>{detail.traceId}</code>,
      });
    }
    if (detail.requestId) {
      detailFacts.push({
        label: 'Request ID',
        value: <code>{detail.requestId}</code>,
      });
    }
    if (detail.parentOccurrenceId) {
      detailFacts.push({
        label: 'Parent occurrence',
        value: <code>{detail.parentOccurrenceId}</code>,
      });
    }
    if (typeof detail.retryable === 'boolean') {
      detailFacts.push({
        label: 'Retryable',
        value: detail.retryable ? 'Yes' : 'No',
      });
    }
    detailFacts.push({
      label: 'Fingerprint',
      value: (
        <>
          <code>{detail.fingerprint}</code>{' '}
          <span className="muted">({detail.fingerprintVersion})</span>
        </>
      ),
    });
    if (detail.exceptionType) {
      detailFacts.push({
        label: 'Exception type',
        value: detail.exceptionType,
      });
    }
    for (const [name, value] of details) {
      detailFacts.push({ label: name, value });
    }
  }

  return (
    <section className="card" aria-labelledby="diagnostics-occurrences-heading">
      <h2 id="diagnostics-occurrences-heading" tabIndex={-1}>
        Errors and warnings
      </h2>
      <p className="muted small">
        Recent stored errors and warnings from the host and runtime. Debug
        records are not shown. Values are redacted by the host.
      </p>

      <form
        className="diagnostic-filters"
        aria-label="Diagnostic filters"
        onSubmit={applyFilters}
      >
        <label className="field">
          <span>Time range</span>
          <select
            aria-label="Time range"
            value={draft.range}
            onChange={updateDraft('range')}
          >
            {DIAGNOSTIC_TIME_RANGES.map((range) => (
              <option key={range.value} value={range.value}>
                {range.label}
              </option>
            ))}
          </select>
        </label>
        <label className="field">
          <span>Severity</span>
          <select
            aria-label="Severity"
            value={draft.severity}
            onChange={updateDraft('severity')}
          >
            {DIAGNOSTIC_SEVERITIES.map((severity) => (
              <option key={severity.value} value={severity.value}>
                {severity.label}
              </option>
            ))}
          </select>
        </label>
        <label className="field">
          <span>Category</span>
          <select
            aria-label="Category"
            value={draft.category}
            onChange={updateDraft('category')}
          >
            <option value="">All categories</option>
            {DIAGNOSTIC_CATEGORIES.map((category) => (
              <option key={category} value={category}>
                {category}
              </option>
            ))}
          </select>
        </label>
        <label className="field">
          <span>Boundary</span>
          <select
            aria-label="Boundary"
            value={draft.boundary}
            onChange={updateDraft('boundary')}
          >
            <option value="">All boundaries</option>
            {DIAGNOSTIC_BOUNDARIES.map((boundary) => (
              <option key={boundary} value={boundary}>
                {boundary}
              </option>
            ))}
          </select>
        </label>
        <label className="field" htmlFor={`${idPrefix}-workflow`}>
          <span>Workflow</span>
          <input
            id={`${idPrefix}-workflow`}
            type="text"
            value={draft.workflow}
            onChange={updateDraft('workflow')}
            placeholder="id@version"
          />
        </label>
        <label className="field" htmlFor={`${idPrefix}-run`}>
          <span>Run ID</span>
          <input
            id={`${idPrefix}-run`}
            type="text"
            value={draft.run}
            onChange={updateDraft('run')}
          />
        </label>
        <label className="field" htmlFor={`${idPrefix}-step`}>
          <span>Step ID</span>
          <input
            id={`${idPrefix}-step`}
            type="text"
            value={draft.step}
            onChange={updateDraft('step')}
          />
        </label>
        <label className="field" htmlFor={`${idPrefix}-provider`}>
          <span>Provider</span>
          <input
            id={`${idPrefix}-provider`}
            type="text"
            value={draft.provider}
            onChange={updateDraft('provider')}
          />
        </label>
        <label className="field" htmlFor={`${idPrefix}-integration`}>
          <span>Integration</span>
          <input
            id={`${idPrefix}-integration`}
            type="text"
            value={draft.integration}
            onChange={updateDraft('integration')}
          />
        </label>
        <label className="field" htmlFor={`${idPrefix}-fingerprint`}>
          <span>Fingerprint</span>
          <input
            id={`${idPrefix}-fingerprint`}
            type="text"
            value={draft.fingerprint}
            onChange={updateDraft('fingerprint')}
          />
        </label>
        <div className="actions diagnostic-filter-actions">
          <BusyButton
            className="primary"
            type="submit"
            busy={loading}
            busyLabel="Loading errors and warnings…"
          >
            Apply filters
          </BusyButton>
          <button type="button" onClick={resetFilters} disabled={loading}>
            Reset filters
          </button>
          <button type="button" onClick={refresh} disabled={loading}>
            Refresh
          </button>
        </div>
      </form>

      {runtimeUnavailable && (
        <p className="notice notice-warning" role="status">
          Runtime diagnostics are unavailable. Showing host records only.
        </p>
      )}
      {error !== null && <ErrorNotice error={error} />}
      {items === null && loading && (
        <LoadingState label="Loading errors and warnings…" />
      )}

      {items !== null && (
        <>
          {groups.length > 0 && (
            <>
              <h3>Fingerprint groups</h3>
              <div className="diagnostic-groups">
                {groups.map((group) => (
                  <details className="diagnostic-group" key={group.key}>
                    <summary>
                      <span
                        className={`diagnostic-severity severity-${severityTone(
                          group.severity,
                        )}`}
                      >
                        {severityLabel(group.severity)}
                      </span>{' '}
                      <code>{group.code}</code>{' '}
                      <span>{oneLine(group.message)}</span>{' '}
                      <span className="muted small">
                        {group.count}{' '}
                        {group.count === 1 ? 'occurrence' : 'occurrences'} ·
                        last {when(group.lastSeenAt)}
                      </span>
                    </summary>
                    <ul className="diagnostic-group-list">
                      {group.occurrences.map((occurrence) => {
                        const links = diagnosticLinks(occurrence);
                        return (
                          <li key={occurrence.occurrenceId}>
                            <span className="muted">
                              {when(occurrence.timestamp)}
                            </span>{' '}
                            <code>{occurrence.operation}</code>{' '}
                            {links.runPath && occurrence.runId && (
                              <>
                                <Link to={links.runPath}>
                                  Run {occurrence.runId}
                                </Link>{' '}
                              </>
                            )}
                            {links.stepPath && occurrence.stepId && (
                              <Link to={links.stepPath}>
                                Step {occurrence.stepId}
                              </Link>
                            )}
                          </li>
                        );
                      })}
                    </ul>
                  </details>
                ))}
              </div>
            </>
          )}

          {pageItems.length === 0 ? (
            <EmptyState>
              No errors or warnings match these filters.
            </EmptyState>
          ) : (
            <>
              <h3>Occurrence list</h3>
              <div
                className="table-wrap"
                role="region"
                aria-label="Diagnostic occurrences table"
                tabIndex={0}
              >
                <table className="table">
                  <thead>
                    <tr>
                      <th>Time</th>
                      <th>Severity</th>
                      <th>Code</th>
                      <th>Category and boundary</th>
                      <th>Operation</th>
                      <th>Message</th>
                      <th>Context</th>
                      <th>Details</th>
                    </tr>
                  </thead>
                  <tbody>
                    {pageItems.map((occurrence) => {
                      const links = diagnosticLinks(occurrence);
                      return (
                        <tr key={occurrence.occurrenceId}>
                          <td className="muted">
                            {when(occurrence.timestamp)}
                          </td>
                          <td>
                            <span
                              className={`diagnostic-severity severity-${severityTone(
                                occurrence.severity,
                              )}`}
                            >
                              {severityLabel(occurrence.severity)}
                            </span>
                          </td>
                          <td>
                            <code>{occurrence.code}</code>
                          </td>
                          <td className="muted small">
                            {occurrence.category}
                            <br />
                            {occurrence.sourceBoundary}
                          </td>
                          <td>
                            <code>{occurrence.operation}</code>
                          </td>
                          <td>{oneLine(occurrence.message)}</td>
                          <td className="small">
                            {links.runPath && occurrence.runId && (
                              <div>
                                <Link to={links.runPath}>
                                  Run {occurrence.runId}
                                </Link>
                              </div>
                            )}
                            {links.stepPath && occurrence.stepId && (
                              <div>
                                <Link to={links.stepPath}>
                                  Step {occurrence.stepId}
                                  {typeof occurrence.attempt === 'number'
                                    ? ` attempt ${occurrence.attempt}`
                                    : ''}
                                </Link>
                              </div>
                            )}
                            {occurrence.providerId && (
                              <div className="muted">
                                Provider {occurrence.providerId}
                              </div>
                            )}
                            {occurrence.integrationId && (
                              <div className="muted">
                                Integration {occurrence.integrationId}
                              </div>
                            )}
                            {!links.runPath &&
                              !links.stepPath &&
                              !occurrence.providerId &&
                              !occurrence.integrationId && (
                                <span className="muted">—</span>
                              )}
                          </td>
                          <td>
                            <button
                              type="button"
                              className="link-button"
                              onClick={() =>
                                void openDetail(occurrence.occurrenceId)
                              }
                            >
                              View details for {occurrence.occurrenceId}
                            </button>
                          </td>
                        </tr>
                      );
                    })}
                  </tbody>
                </table>
              </div>
              <div className="diagnostic-pagination">
                <p className="muted small">
                  Showing {showingFrom}–{showingTo} of {total}
                </p>
                <div className="actions">
                  <BusyButton
                    busy={loading}
                    busyLabel="Loading…"
                    disabled={!hasPrevious || loading}
                    onClick={() => void load(applied, Math.max(0, offset - PAGE_LIMIT))}
                  >
                    Previous page
                  </BusyButton>
                  <BusyButton
                    busy={loading}
                    busyLabel="Loading…"
                    disabled={!hasNext || loading}
                    onClick={() => void load(applied, offset + PAGE_LIMIT)}
                  >
                    Next page
                  </BusyButton>
                </div>
              </div>
            </>
          )}
        </>
      )}

      {selectedId !== null && (
        <div className="diagnostic-detail" aria-live="polite">
          <div className="diagnostic-detail-header">
            <h3>Occurrence details</h3>
            <button type="button" onClick={closeDetail}>
              Close details
            </button>
          </div>
          {detailLoading && <LoadingState label="Loading occurrence…" />}
          {detailError !== null && <ErrorNotice error={detailError} />}
          {detail !== null && (
            <dl className="facts">
              {detailFacts.map((fact, index) => (
                <Fragment key={`${fact.label}-${index}`}>
                  <dt>{fact.label}</dt>
                  <dd>{fact.value}</dd>
                </Fragment>
              ))}
            </dl>
          )}
        </div>
      )}
    </section>
  );
}
