import { Link } from 'react-router-dom';
import type { DiagnosticOccurrence } from '../../api/client';
import {
  diagnosticLinks,
  severityLabel,
  severityTone,
} from '../../lib/diagnostics';
import { oneLine, when } from '../../lib/format';
import { BusyButton, EmptyState } from '../Feedback';

interface DiagnosticOccurrenceListProps {
  pageItems: DiagnosticOccurrence[];
  total: number;
  offset: number;
  loading: boolean;
  onOpenDetail: (occurrenceId: string) => void;
  onPrevious: () => void;
  onNext: () => void;
}

export function DiagnosticOccurrenceList({
  pageItems,
  total,
  offset,
  loading,
  onOpenDetail,
  onPrevious,
  onNext,
}: DiagnosticOccurrenceListProps) {
  if (pageItems.length === 0) {
    return (
      <EmptyState>No errors or warnings match these filters.</EmptyState>
    );
  }

  const hasPrevious = offset > 0;
  const hasNext = offset + pageItems.length < total;
  const showingFrom = total === 0 ? 0 : pageItems.length === 0 ? 0 : offset + 1;
  const showingTo = offset + pageItems.length;

  return (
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
                  <td className="muted">{when(occurrence.timestamp)}</td>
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
                        <Link to={links.runPath}>Run {occurrence.runId}</Link>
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
                      onClick={() => onOpenDetail(occurrence.occurrenceId)}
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
            onClick={onPrevious}
          >
            Previous page
          </BusyButton>
          <BusyButton
            busy={loading}
            busyLabel="Loading…"
            disabled={!hasNext || loading}
            onClick={onNext}
          >
            Next page
          </BusyButton>
        </div>
      </div>
    </>
  );
}
