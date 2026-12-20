import { Fragment, type ReactNode } from 'react';
import { Link } from 'react-router-dom';
import type { DiagnosticOccurrence } from '../../api/client';
import {
  diagnosticLinks,
  safeDetailEntries,
  severityLabel,
} from '../../lib/diagnostics';
import { oneLine, when } from '../../lib/format';
import { ErrorNotice, LoadingState, type ErrorState } from '../Feedback';

interface DiagnosticDetailPaneProps {
  detail: DiagnosticOccurrence | null;
  loading: boolean;
  error: ErrorState | null;
  onClose: () => void;
}

function buildDetailFacts(
  detail: DiagnosticOccurrence,
): Array<{ label: string; value: ReactNode }> {
  const detailFacts: Array<{ label: string; value: ReactNode }> = [];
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
  return detailFacts;
}

export function DiagnosticDetailPane({
  detail,
  loading,
  error,
  onClose,
}: DiagnosticDetailPaneProps) {
  const detailFacts = detail === null ? [] : buildDetailFacts(detail);

  return (
    <div className="diagnostic-detail" aria-live="polite">
      <div className="diagnostic-detail-header">
        <h3>Occurrence details</h3>
        <button type="button" onClick={onClose}>
          Close details
        </button>
      </div>
      {loading && <LoadingState label="Loading occurrence…" />}
      {error !== null && <ErrorNotice error={error} />}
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
  );
}
