import { useEffect, useState, type FormEvent } from 'react';
import { Link, useParams, useSearchParams } from 'react-router-dom';
import {
  operationsApi,
  type Commitment,
  type DefinitionSummary,
  type OperationsTimelineEntry,
  type RecordTypeDefinition,
} from '../api/operationsApi';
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
import {
  ArtifactEvidenceList,
  LinkedRunList,
  OperationsNav,
  TimelineList,
  displayValue,
  fieldEntries,
  formatDateTime,
} from './operations/shared';

export function OperationDetailPage() {
  const { operationId = '' } = useParams();
  return (
    <SessionPermissionsBoundary>
      <OperationDetailContent key={operationId} operationId={operationId} />
    </SessionPermissionsBoundary>
  );
}

function OperationDetailContent({ operationId }: { operationId: string }) {
  const { can, permissions } = useSessionPermissions();
  const canRead = can('operations.read');
  const canWrite = can('operations.write');
  const [searchParams] = useSearchParams();
  const selectedCommitmentId = searchParams.get('commitment') ?? '';
  const [commitment, setCommitment] = useState<Commitment | null>(null);
  const [commitmentError, setCommitmentError] = useState<string | null>(null);
  useEffect(() => {
    if (!selectedCommitmentId || !canRead) {
      setCommitment(null);
      setCommitmentError(null);
      return;
    }
    let active = true;
    setCommitment(null);
    setCommitmentError(null);
    operationsApi
      .operationCommitment(operationId, selectedCommitmentId)
      .then((result) => {
        if (active) {
          setCommitment(result);
        }
      })
      .catch(() => {
        if (active) {
          setCommitmentError('This commitment was not found on the operation.');
        }
      });
    return () => {
      active = false;
    };
  }, [canRead, operationId, selectedCommitmentId]);
  const load = () =>
    Promise.all([
      operationsApi.operation(operationId),
      operationsApi.operationRecords(operationId),
      operationsApi.operationLinks(operationId),
      operationsApi.operationTimeline(operationId),
      operationsApi.recordTypes(),
      operationsApi.operationRuns(operationId),
      operationsApi.operationEvidence(operationId),
    ]).then(([operation, records, links, timeline, recordTypes, runs, evidence]) => ({
      operation,
      records: records.items,
      links: links.items,
      timeline: timeline.items,
      nextCursor: timeline.nextCursor ?? null,
      recordTypes: recordTypes.items,
      runs: runs.items,
      runRequests: runs.requests,
      evidence: evidence.items,
    }));
  const { data, error, busy, reload } = useAsyncLoad(load, canRead);
  useDeepLinkFocus(
    selectedCommitmentId ? `commitment-${selectedCommitmentId}` : null,
    data !== null && (commitment !== null || commitmentError !== null),
  );
  const [extraTimeline, setExtraTimeline] = useState<OperationsTimelineEntry[]>([]);
  const [cursor, setCursor] = useState<string | null | undefined>(undefined);
  const [loadingMore, setLoadingMore] = useState(false);
  const [timelineError, setTimelineError] = useState<string | null>(null);
  const [recordTypes, setRecordTypes] = useState<DefinitionSummary[]>([]);
  const [recordTypeKey, setRecordTypeKey] = useState('engagement_intake');
  const [recordTypeDefinition, setRecordTypeDefinition] =
    useState<RecordTypeDefinition | null>(null);
  const [recordTypeError, setRecordTypeError] = useState<string | null>(null);
  const [recordState, setRecordState] = useState('');
  const [recordValues, setRecordValues] = useState<Record<string, string | boolean>>({});
  const [formError, setFormError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);

  useEffect(() => {
    if (data?.recordTypes) {
      setRecordTypes(data.recordTypes);
      if (!data.recordTypes.some((item) => item.typeKey === recordTypeKey)) {
        setRecordTypeKey(data.recordTypes[0]?.typeKey ?? '');
      }
    }
  }, [data?.recordTypes, recordTypeKey]);

  useEffect(() => {
    if (!canRead || !recordTypeKey) {
      setRecordTypeDefinition(null);
      return;
    }
    let active = true;
    setRecordTypeError(null);
    operationsApi
      .recordType(recordTypeKey)
      .then((definition) => {
        if (active) {
          setRecordTypeDefinition(definition);
        }
      })
      .catch((cause: unknown) => {
        if (active) {
          setRecordTypeDefinition(null);
          setRecordTypeError(
            cause instanceof Error ? cause.message : 'Could not load record fields.',
          );
        }
      });
    return () => {
      active = false;
    };
  }, [canRead, recordTypeKey]);

  if (!canRead) {
    return (
      <>
        <PageHeader title="Operation" back={{ to: '/operations', label: 'Operations' }} />
        <PermissionDenied>
          {permissionRequiredText(
            'Viewing an operation',
            'operations.read',
            permissions,
          ) ?? 'Operations need the operations.read permission.'}
        </PermissionDenied>
      </>
    );
  }

  const timeline = data
    ? [...data.timeline, ...extraTimeline]
    : extraTimeline;
  const nextCursor = cursor === undefined ? (data?.nextCursor ?? null) : cursor;
  const loadMore = async () => {
    if (!nextCursor) {
      return;
    }
    setTimelineError(null);
    setLoadingMore(true);
    try {
      const page = await operationsApi.operationTimeline(operationId, nextCursor);
      setExtraTimeline((current) => [...current, ...page.items]);
      setCursor(page.nextCursor ?? null);
    } catch (cause) {
      setTimelineError(
        cause instanceof Error ? cause.message : 'Could not load timeline.',
      );
    } finally {
      setLoadingMore(false);
    }
  };

  const submitRecord = async (event: FormEvent) => {
    event.preventDefault();
    setFormError(null);
    const fields = recordTypeDefinition?.schema.fields ?? [];
    const data: Record<string, unknown> = {};
    try {
      for (const field of fields) {
        const raw = recordValues[field.name];
        if (field.type === 'boolean') {
          data[field.name] = raw === true;
          continue;
        }
        const text = typeof raw === 'string' ? raw.trim() : '';
        if (!text) {
          continue;
        }
        if (field.type === 'number' || field.type === 'integer') {
          const value = Number(text);
          if (Number.isNaN(value)) {
            throw new Error(`${field.name} must be a number.`);
          }
          data[field.name] = field.type === 'integer' ? Math.trunc(value) : value;
        } else if (field.type === 'list') {
          data[field.name] = text
            .split(',')
            .map((item) => item.trim())
            .filter(Boolean);
        } else {
          data[field.name] = text;
        }
      }
    } catch (cause) {
      setFormError(cause instanceof Error ? cause.message : 'Invalid record data.');
      return;
    }
    setSubmitting(true);
    try {
      await operationsApi.createOperationRecord(operationId, {
        recordTypeKey: recordTypeKey.trim(),
        state: recordState.trim() || undefined,
        data,
      });
      setRecordValues({});
      reload();
    } catch (cause) {
      setFormError(
        cause instanceof Error ? cause.message : 'Could not add record.',
      );
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <>
      <PageHeader
        title={data?.operation.title ?? 'Operation'}
        description={
          data
            ? `${data.operation.operationTypeKey} v${data.operation.operationTypeVersion}`
            : undefined
        }
        back={{ to: '/operations', label: 'Operations' }}
      />
      <OperationsNav />
      {busy && !data && <LoadingState label="Loading operation…" />}
      {error && (
        <ErrorNotice
          error={error}
          title="Could not load operation"
          onRetry={reload}
        />
      )}
      {data && (
        <div className="operations-stack">
          {selectedCommitmentId && (
            <section
              className="card"
              id={`commitment-${selectedCommitmentId}`}
              tabIndex={commitment || commitmentError ? -1 : undefined}
              aria-current={commitment || commitmentError ? 'true' : undefined}
              aria-label="Commitment"
            >
              <h2>Commitment</h2>
              {commitmentError && <ErrorNotice message={commitmentError} />}
              {!commitmentError && !commitment && (
                <LoadingState label="Loading commitment…" />
              )}
              {commitment && (
                <p>
                  <strong>{commitment.title || commitment.kind}</strong> ·{' '}
                  <span className="badge">{commitment.state}</span> · due{' '}
                  {formatDateTime(
                    commitment.effectiveDueAt ?? commitment.dueAt,
                  )}
                </p>
              )}
            </section>
          )}
          <section className="card" aria-labelledby="operation-fields-heading">
            <h2 id="operation-fields-heading">Details</h2>
            <p>
              State: <span className="badge">{data.operation.state}</span> ·
              Priority: {data.operation.priority} · Updated:{' '}
              {formatDateTime(data.operation.updatedAt)}
            </p>
            {data.operation.description && <p>{data.operation.description}</p>}
            <h3>Fields</h3>
            {fieldEntries(data.operation.fields).length === 0 ? (
              <EmptyState>This operation has no fields.</EmptyState>
            ) : (
              <div className="table-wrap">
                <table className="table">
                  <thead>
                    <tr>
                      <th>Field</th>
                      <th>Value</th>
                    </tr>
                  </thead>
                  <tbody>
                    {fieldEntries(data.operation.fields).map(([key, value]) => (
                      <tr key={key}>
                        <td>{key}</td>
                        <td>{displayValue(value)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </section>

          <section className="card" aria-labelledby="operation-links-heading">
            <h2 id="operation-links-heading">Links</h2>
            {data.links.length === 0 ? (
              <EmptyState>No external links yet.</EmptyState>
            ) : (
              <ul>
                {data.links.map((link) => (
                  <li key={link.linkId}>
                    {link.relation}:{' '}
                    {link.targetType === 'project' ? (
                      <Link to={`/projects/${encodeURIComponent(link.targetId)}`}>
                        {link.targetType} {link.targetId}
                      </Link>
                    ) : link.targetType === 'run' ? (
                      <Link to={`/runs/${encodeURIComponent(link.targetId)}`}>
                        {link.targetType} {link.targetId}
                      </Link>
                    ) : (
                      <span>
                        {link.targetType} {link.targetId}
                      </span>
                    )}
                  </li>
                ))}
              </ul>
            )}
          </section>

          <section className="card" aria-labelledby="operation-runs-heading">
            <h2 id="operation-runs-heading">Linked runs</h2>
            <LinkedRunList
              runs={data.runs}
              requests={data.runRequests}
            />
          </section>

          <section className="card" aria-labelledby="operation-evidence-heading">
            <h2 id="operation-evidence-heading">Artifact evidence</h2>
            <ArtifactEvidenceList items={data.evidence} />
          </section>

          <section className="card" aria-labelledby="operation-records-heading">
            <h2 id="operation-records-heading">Records</h2>
            {data.records.length === 0 ? (
              <EmptyState>No records yet.</EmptyState>
            ) : (
              <div className="table-wrap">
                <table className="table">
                  <thead>
                    <tr>
                      <th>Type</th>
                      <th>State</th>
                      <th>Data</th>
                      <th>Updated</th>
                    </tr>
                  </thead>
                  <tbody>
                    {data.records.map((record) => (
                      <tr key={record.recordId}>
                        <td>
                          {record.recordTypeKey} v{record.recordTypeVersion}
                        </td>
                        <td>
                          <span className="badge">{record.state}</span>
                        </td>
                        <td>
                          {fieldEntries(record.data)
                            .map(([key, value]) => `${key}: ${displayValue(value)}`)
                            .join(' · ') || '—'}
                        </td>
                        <td>{formatDateTime(record.updatedAt)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
            {canWrite ? (
              <form className="operations-form" onSubmit={submitRecord}>
                <h3>Add record</h3>
                <label className="field">
                  <span>Record type key</span>
                  <select
                    value={recordTypeKey}
                    onChange={(event) => {
                      setRecordTypeKey(event.target.value);
                      setRecordValues({});
                    }}
                    required
                  >
                    {recordTypes.length === 0 && (
                      <option value="">{recordTypeKey || 'No record types'}</option>
                    )}
                    {recordTypes.map((definition) => (
                      <option key={definition.typeKey} value={definition.typeKey}>
                        {definition.typeKey}
                      </option>
                    ))}
                  </select>
                </label>
                <label className="field">
                  <span>State (optional)</span>
                  <input
                    value={recordState}
                    onChange={(event) => setRecordState(event.target.value)}
                  />
                </label>
                {recordTypeError && (
                  <ErrorNotice
                    message={recordTypeError}
                    title="Could not load record fields"
                  />
                )}
                {recordTypeDefinition?.schema.fields.map((field) => {
                  const id = `record-field-${field.name}`;
                  const value = recordValues[field.name];
                  if (field.type === 'boolean') {
                    return (
                      <label className="field checkbox-field" key={field.name}>
                        <input
                          id={id}
                          type="checkbox"
                          checked={value === true}
                          onChange={(event) =>
                            setRecordValues((current) => ({
                              ...current,
                              [field.name]: event.target.checked,
                            }))
                          }
                        />
                        <span>{field.name}</span>
                      </label>
                    );
                  }
                  if (field.type === 'enum') {
                    return (
                      <label className="field" key={field.name}>
                        <span>{field.name}</span>
                        <select
                          value={typeof value === 'string' ? value : ''}
                          required={field.required}
                          onChange={(event) =>
                            setRecordValues((current) => ({
                              ...current,
                              [field.name]: event.target.value,
                            }))
                          }
                        >
                          <option value="">Select…</option>
                          {(field.enumValues ?? []).map((option) => (
                            <option key={option} value={option}>
                              {option}
                            </option>
                          ))}
                        </select>
                      </label>
                    );
                  }
                  return (
                    <label className="field" key={field.name}>
                      <span>{field.name}</span>
                      <input
                        value={typeof value === 'string' ? value : ''}
                        type={
                          field.type === 'number' || field.type === 'integer'
                            ? 'number'
                            : 'text'
                        }
                        required={field.required}
                        placeholder={
                          field.type === 'list'
                            ? 'Comma-separated values'
                            : field.type === 'date_time'
                              ? 'ISO 8601 date-time'
                              : undefined
                        }
                        onChange={(event) =>
                          setRecordValues((current) => ({
                            ...current,
                            [field.name]: event.target.value,
                          }))
                        }
                      />
                    </label>
                  );
                })}
                {formError && (
                  <ErrorNotice message={formError} title="Could not save" />
                )}
                <div className="actions">
                  <button
                    className="primary"
                    type="submit"
                    disabled={submitting || !recordTypeDefinition}
                  >
                    {submitting ? 'Adding…' : 'Add record'}
                  </button>
                </div>
              </form>
            ) : (
              <p className="muted small">
                Adding records needs the operations.write permission.
              </p>
            )}
          </section>

          <section className="card" aria-labelledby="operation-timeline-heading">
            <h2 id="operation-timeline-heading">Timeline</h2>
            {timelineError && (
              <ErrorNotice message={timelineError} title="Could not load timeline" />
            )}
            <TimelineList
              entries={timeline}
              nextCursor={nextCursor}
              onLoadMore={() => void loadMore()}
              loadingMore={loadingMore}
            />
          </section>
        </div>
      )}
    </>
  );
}
