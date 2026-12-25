import { useEffect, useRef, useState } from 'react';
import {
  api,
  type ReportGeneration,
  type ReportGenerationRefreshRequest,
} from '../../api/client';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  errorState,
  type ErrorState,
} from '../Feedback';
import { StatusBadge } from '../StatusBadge';
import { when } from '../../lib/format';
import { permissionRequiredText } from '../../lib/permissions';
import { useSessionPermissions } from '../../lib/sessionPermissions';
import { useAsyncLoad } from '../../lib/useAsyncLoad';
import {
  generationErrorText,
  isGenerationActive,
  reportFormatLabels,
} from '../../lib/reporting';
import { GenerationDetail } from './GenerationDetail';
import { GenerationCompare } from './GenerationCompare';

type Scope =
  | { kind: 'organization'; organizationId: string }
  | { kind: 'project'; projectId: string };

const emptyRefresh: ReportGenerationRefreshRequest = {};

function scopeKey(scope: Scope) {
  return scope.kind === 'organization'
    ? `organization:${scope.organizationId}`
    : `project:${scope.projectId}`;
}

export function ReportGenerationHistory({
  scope,
  refreshToken = 0,
}: {
  scope: Scope;
  refreshToken?: number;
}) {
  const { permissions, can } = useSessionPermissions();
  const canRead = can('reporting.read', 'read');
  const canGenerate = can('reporting.generate', 'run');
  const key = scopeKey(scope);
  const load = () =>
    scope.kind === 'organization'
      ? api.organizationGenerations(scope.organizationId)
      : api.projectGenerations(scope.projectId);
  const { data, error, busy, reload } = useAsyncLoad(load, canRead);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [detail, setDetail] = useState<ReportGeneration | null>(null);
  const [detailBusy, setDetailBusy] = useState(false);
  const [detailError, setDetailError] = useState<ErrorState | null>(null);
  const [detailToken, setDetailToken] = useState(0);
  const [actionBusy, setActionBusy] = useState<string | null>(null);
  const [actionError, setActionError] = useState<ErrorState | null>(null);
  const [actionStatus, setActionStatus] = useState<string | null>(null);
  const [compareA, setCompareA] = useState('');
  const [compareB, setCompareB] = useState('');
  const alive = useRef(true);
  const mounted = useRef(false);
  const reloadRef = useRef(reload);
  reloadRef.current = reload;
  const generations = data ?? [];
  const hasActive = generations.some((job) => isGenerationActive(job.state));
  const selectedRow = generations.find((job) => job.generationId === selectedId);
  const selectedUpdatedAt = selectedRow?.updatedAt;

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  useEffect(() => {
    setSelectedId(null);
    setDetail(null);
    setDetailError(null);
    setCompareA('');
    setCompareB('');
    setActionError(null);
    setActionStatus(null);
  }, [key, refreshToken]);

  useEffect(() => {
    if (!mounted.current) {
      mounted.current = true;
      return;
    }
    reloadRef.current();
  }, [refreshToken, key]);

  useEffect(() => {
    if (!hasActive || !canRead) {
      return;
    }
    const timer = window.setInterval(() => {
      if (alive.current) {
        reloadRef.current();
      }
    }, 2000);
    return () => window.clearInterval(timer);
  }, [hasActive, canRead, key]);

  useEffect(() => {
    if (!selectedId || !canRead) {
      setDetail(null);
      setDetailError(null);
      return;
    }
    let active = true;
    setDetailBusy(true);
    setDetailError(null);
    const request =
      scope.kind === 'organization'
        ? api.organizationGeneration(scope.organizationId, selectedId)
        : api.projectGeneration(scope.projectId, selectedId);
    request
      .then((result) => {
        if (active) {
          setDetail(result);
        }
      })
      .catch((cause: unknown) => {
        if (active) {
          setDetailError(errorState(cause));
        }
      })
      .finally(() => {
        if (active) {
          setDetailBusy(false);
        }
      });
    return () => {
      active = false;
    };
    // key covers scope; selectedUpdatedAt refreshes detail during polling.
  }, [canRead, detailToken, key, selectedId, selectedUpdatedAt]);

  if (!canRead) {
    return (
      <PermissionDenied>
        {permissionRequiredText(
          'Viewing report generation history',
          'reporting.read',
          permissions,
        ) ?? 'Viewing report generation history needs the reporting.read permission.'}
      </PermissionDenied>
    );
  }

  const runAction = async (
    kind: 'cancel' | 'refresh' | 'regenerate',
    job: ReportGeneration,
  ) => {
    if (!canGenerate || actionBusy) {
      return;
    }
    setActionBusy(kind);
    setActionError(null);
    setActionStatus(null);
    try {
      let result: ReportGeneration;
      if (scope.kind === 'organization') {
        result =
          kind === 'cancel'
            ? await api.cancelOrganizationGeneration(
                scope.organizationId,
                job.generationId,
              )
            : kind === 'refresh'
              ? await api.refreshOrganizationGeneration(
                  scope.organizationId,
                  job.generationId,
                  emptyRefresh,
                )
              : await api.regenerateOrganizationGeneration(
                  scope.organizationId,
                  job.generationId,
                );
      } else {
        result =
          kind === 'cancel'
            ? await api.cancelProjectGeneration(scope.projectId, job.generationId)
            : kind === 'refresh'
              ? await api.refreshProjectGeneration(
                  scope.projectId,
                  job.generationId,
                  emptyRefresh,
                )
              : await api.regenerateProjectGeneration(
                  scope.projectId,
                  job.generationId,
                );
      }
      if (!alive.current) {
        return;
      }
      setActionStatus(
        kind === 'cancel'
          ? `Cancellation requested for ${result.generationId}.`
          : `Generation ${result.generationId} queued (${result.requestKind}).`,
      );
      if (kind === 'refresh' || kind === 'regenerate') {
        setSelectedId(result.generationId);
      } else {
        setDetailToken((value) => value + 1);
      }
      reloadRef.current();
    } catch (cause) {
      if (alive.current) {
        setActionError(
          errorState(cause, () => {
            setActionError(null);
            setDetailToken((value) => value + 1);
            reloadRef.current();
          }),
        );
      }
    } finally {
      if (alive.current) {
        setActionBusy(null);
      }
    }
  };

  const shownDetail =
    detail?.generationId === selectedId ? detail : selectedRow ?? null;

  return (
    <div className="report-generation-history">
      <div className="actions">
        <BusyButton
          busy={busy && generations.length > 0}
          busyLabel="Refreshing…"
          onClick={() => reloadRef.current()}
        >
          Refresh history
        </BusyButton>
        {hasActive && (
          <span className="muted small" role="status">
            Active jobs refresh automatically every 2 seconds.
          </span>
        )}
      </div>
      {busy && generations.length === 0 && (
        <LoadingState label="Loading report generations…" />
      )}
      {error && (
        <ErrorNotice
          title="Could not load report generations"
          error={error}
          onRetry={() => reloadRef.current()}
        />
      )}
      {actionError && (
        <ErrorNotice title="Generation action failed" error={actionError} />
      )}
      {actionStatus && (
        <p className="notice notice-success" role="status">
          {actionStatus}
        </p>
      )}
      {generations.length === 0 && !busy && !error ? (
        <EmptyState>No report generations have been requested yet.</EmptyState>
      ) : generations.length > 0 ? (
        <div
          className="table-wrap"
          role="region"
          aria-label="Report generation history"
          tabIndex={0}
        >
          <table className="table">
            <caption>Report generation history, newest first</caption>
            <thead>
              <tr>
                <th scope="col">Generation</th>
                <th scope="col">Report</th>
                <th scope="col">Format</th>
                <th scope="col">State</th>
                <th scope="col">Updated</th>
                <th scope="col">Actions</th>
              </tr>
            </thead>
            <tbody>
              {generations.map((job) => {
                const active = isGenerationActive(job.state);
                const isSelected = job.generationId === selectedId;
                return (
                  <tr key={job.generationId} aria-selected={isSelected}>
                    <th scope="row">
                      <code>{job.generationId}</code>
                    </th>
                    <td>
                      {job.reportKey} v{job.definitionVersion}
                      <br />
                      <span className="muted small">
                        template {job.templateKey} v{job.templateVersion}
                      </span>
                    </td>
                    <td>{reportFormatLabels[job.format] ?? job.format}</td>
                    <td>
                      <StatusBadge status={job.state} />
                      {active && (
                        <span className="muted small">
                          {' '}
                          attempt {job.attempts}/{job.maxAttempts}
                        </span>
                      )}
                      {job.cancellationRequested && (
                        <span className="muted small"> · cancel requested</span>
                      )}
                      {job.state === 'failed' && (
                        <div className="small" role="status">
                          {generationErrorText(job.errorCode)}{' '}
                          <code>{job.errorCode}</code>
                        </div>
                      )}
                    </td>
                    <td>{when(job.updatedAt)}</td>
                    <td>
                      <div className="actions">
                        <button
                          type="button"
                          onClick={() => {
                            setSelectedId(job.generationId);
                            setActionError(null);
                            setActionStatus(null);
                          }}
                        >
                          View details
                        </button>
                        {job.state === 'completed' && job.outputContentUrl && (
                          <a
                            href={job.outputContentUrl}
                            download={`report-${job.reportKey}-v${job.definitionVersion}.${job.format}`}
                          >
                            Download {job.format.toUpperCase()}
                          </a>
                        )}
                        {canGenerate && active && (
                          <BusyButton
                            busy={actionBusy === 'cancel'}
                            busyLabel="Cancelling…"
                            onClick={() => void runAction('cancel', job)}
                          >
                            Cancel generation
                          </BusyButton>
                        )}
                      </div>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      ) : null}

      {shownDetail && (
        <GenerationDetail
          detail={shownDetail}
          detailBusy={detailBusy}
          detailError={detailError}
          canGenerate={canGenerate}
          permissions={permissions}
          actionBusy={actionBusy}
          onAction={(kind, job) => void runAction(kind, job)}
          onSelectGeneration={setSelectedId}
          onRetryDetail={() => setDetailToken((value) => value + 1)}
        />
      )}

      <GenerationCompare
        generations={generations}
        compareA={compareA}
        compareB={compareB}
        onCompareAChange={setCompareA}
        onCompareBChange={setCompareB}
      />
    </div>
  );
}
