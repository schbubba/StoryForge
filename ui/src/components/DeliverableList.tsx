import { Link } from 'react-router-dom';
import { artifactBrowserUrl } from '../lib/artifacts';
import type { DeliverableRow } from '../lib/deliverables';

export function DeliverableList({
  projectId,
  rows,
}: {
  projectId: string;
  rows: DeliverableRow[];
}) {
  return (
    <ul className="deliverable-list">
      {rows.map((row) => (
        <li key={row.name} className="deliverable-item">
          <div className="deliverable-head">
            <strong>{row.name}</strong>{' '}
            <span className="muted small">
              {row.model} · from {row.from}
            </span>
          </div>
          {row.versions.length === 0 ? (
            <p className="muted small deliverable-missing">
              Not produced yet.
            </p>
          ) : (
            <ul className="deliverable-versions">
              {row.versions.map((version, index) => (
                <li
                  key={`${version.artifactId}:${version.version ?? 'run'}:${version.attempt ?? 0}:${index}`}
                >
                  {version.version !== null ? (
                    <Link
                      to={artifactBrowserUrl(
                        projectId,
                        version.artifactId,
                        version.version,
                      )}
                    >
                      Open {version.artifactId}@{version.version}
                    </Link>
                  ) : (
                    <span>
                      Artifact <code>{version.artifactId}</code>
                    </span>
                  )}
                  {version.attempt !== undefined && (
                    <span className="muted small">
                      {' '}
                      · attempt {version.attempt}
                    </span>
                  )}
                  {version.runId && (
                    <>
                      {' '}
                      <Link to={`/runs/${version.runId}`}>
                        Run {version.runId}
                      </Link>
                    </>
                  )}
                </li>
              ))}
            </ul>
          )}
        </li>
      ))}
    </ul>
  );
}
