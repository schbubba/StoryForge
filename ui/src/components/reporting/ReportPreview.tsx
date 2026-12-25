import type {
  ReportPreviewDataset,
  ReportPreviewResponse,
} from '../../api/client';
import { ErrorNotice, LoadingState, type ErrorState } from '../Feedback';
import { when } from '../../lib/format';
import { reportSensitivityLabels } from '../../lib/reporting';

function PreviewTable({ dataset }: { dataset: ReportPreviewDataset }) {
  const caption = `${dataset.label} preview (${dataset.bindingId})`;
  return (
    <div className="report-preview-dataset">
      <h4>
        {dataset.label} <span className="badge">{dataset.providerId}</span>
      </h4>
      <p className="muted small">
        {dataset.totalRowCount} total row
        {dataset.totalRowCount === 1 ? '' : 's'} · showing{' '}
        {dataset.returnedRowCount} · preview limit {dataset.previewLimit}
        {dataset.truncated ? ' · truncated for preview' : ''}
      </p>
      {dataset.truncated && (
        <p className="notice notice-warning" role="status">
          Truncation warning: this preview shows only the first{' '}
          {dataset.previewLimit} rows. The full generation uses the definition's
          row limit and reports truncation in its output.
        </p>
      )}
      {dataset.columns.length === 0 || dataset.rows.length === 0 ? (
        <p className="muted">No preview rows are available.</p>
      ) : (
        <div
          className="table-wrap"
          role="region"
          aria-label={caption}
          tabIndex={0}
        >
          <table className="table">
            <caption>{caption}</caption>
            <thead>
              <tr>
                {dataset.columns.map((column) => (
                  <th key={column.name} scope="col">
                    {column.label}
                    <span className="muted small">
                      {' '}
                      ({column.name} ·{' '}
                      {reportSensitivityLabels[column.sensitivity] ??
                        column.sensitivity}
                      {column.redacted ? ' · redacted' : ''})
                    </span>
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {dataset.rows.map((row, rowIndex) => (
                <tr key={`row-${rowIndex}`}>
                  {dataset.columns.map((column, columnIndex) => {
                    const value = row[columnIndex];
                    return (
                      <td key={column.name}>
                        {column.redacted
                          ? 'Redacted'
                          : value === null || value === undefined
                            ? '—'
                            : value}
                      </td>
                    );
                  })}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </div>
  );
}

export function ReportPreview({
  preview,
  busy,
  error,
  title = 'Data preview',
}: {
  preview: ReportPreviewResponse | null;
  busy?: boolean;
  error?: ErrorState | null;
  title?: string;
}) {
  if (busy && !preview) {
    return <LoadingState label="Loading report preview…" />;
  }
  if (error) {
    return <ErrorNotice title="Preview failed" error={error} />;
  }
  if (!preview) {
    return null;
  }
  return (
    <section
      className="report-preview"
      aria-labelledby="report-preview-heading"
      aria-busy={busy || undefined}
    >
      <h3 id="report-preview-heading">{title}</h3>
      <p className="muted small">
        {preview.reportKey} v{preview.definitionVersion} · template{' '}
        {preview.templateKey} v{preview.templateVersion} · as of{' '}
        {when(preview.asOf)} ({preview.timeZone}) · locale {preview.locale}
      </p>
      {busy && (
        <p className="muted small" role="status">
          Refreshing preview…
        </p>
      )}
      {preview.warnings.length > 0 && (
        <ul className="report-preview-warnings">
          {preview.warnings.map((warning) => (
            <li key={warning} className="notice notice-warning" role="status">
              {warning}
            </li>
          ))}
        </ul>
      )}
      {preview.datasets.length === 0 ? (
        <p className="muted">This definition has no previewable data bindings.</p>
      ) : (
        preview.datasets.map((dataset) => (
          <PreviewTable key={dataset.bindingId} dataset={dataset} />
        ))
      )}
      <p className="muted small">
        Preview data is bounded and redacts sensitive fields. It is not a
        generated document.
      </p>
    </section>
  );
}
