import { useEffect, useRef } from 'react';
import { Link } from 'react-router-dom';
import type { ArtifactFamily } from '../api/client';
import { focusDetailElement } from '../lib/detailFocus';
import { when } from '../lib/format';
import { ArtifactDetail, type ArtifactSelection } from './ArtifactDetail';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  type ErrorState,
} from './Feedback';
import { StatusBadge } from './StatusBadge';

function ShownCount(families: ArtifactFamily[]) {
  return families.reduce((sum, family) => sum + family.versions.length, 0);
}

interface ProjectArtifactsSectionProps {
  projectId: string;
  families: ArtifactFamily[];
  runFamilies: ArtifactFamily[];
  runArtifactTotal: number;
  hasMore: boolean;
  pageBusy: boolean;
  error: ErrorState | null;
  selected: ArtifactSelection | null;
  actor: string | null;
  scopes: string[] | null;
  permissions?: string[] | null;
  onSelect: (selection: ArtifactSelection) => void;
  onVersionSelect: (selection: ArtifactSelection) => void;
  onLoadOlder: () => void;
  onReviewChanged: () => void;
}

export function ProjectArtifactsSection({
  projectId,
  families,
  runFamilies,
  runArtifactTotal,
  hasMore,
  pageBusy,
  error,
  selected,
  actor,
  scopes,
  permissions = null,
  onSelect,
  onVersionSelect,
  onLoadOlder,
  onReviewChanged,
}: ProjectArtifactsSectionProps) {
  const detailRef = useRef<HTMLElement>(null);
  const selectedKey = selected
    ? `${selected.projectId}:${selected.artifactId}:${selected.version}`
    : null;
  const previousSelectedKey = useRef<string | null>(selectedKey);

  useEffect(() => {
    if (selectedKey && selectedKey !== previousSelectedKey.current) {
      focusDetailElement(detailRef.current);
    }
    previousSelectedKey.current = selectedKey;
  }, [selectedKey]);

  return (
    <section className="card project-section" aria-labelledby="project-artifacts">
      <h2 id="project-artifacts" tabIndex={-1}>
        Artifacts
      </h2>
      <p className="muted small">
        <Link to={`/artifacts?project=${encodeURIComponent(projectId)}`}>
          Open the artifact browser
        </Link>{' '}
        to search, preview media and compare versions.
      </p>
      {error !== null && <ErrorNotice error={error} />}
      {runFamilies.length === 0 && (
        <EmptyState>
          No artifacts yet.{' '}
          <Link to={`/?project=${encodeURIComponent(projectId)}`}>
            Run a workflow
          </Link>{' '}
          to produce one.
        </EmptyState>
      )}
      {runFamilies.length > 0 && (
        <p className="muted small">
          Showing {ShownCount(runFamilies)} of {runArtifactTotal} artifact
          versions.
          {hasMore && (
            <>
              {' '}
              <BusyButton
                busy={pageBusy}
                busyLabel="Loading older versions…"
                onClick={onLoadOlder}
              >
                Load older versions
              </BusyButton>
            </>
          )}
        </p>
      )}
      {runFamilies.map((family) => (
        <section key={family.artifactId} className="artifact-family">
          <h3>
            {family.versions[0]?.fileName ?? family.artifactId}{' '}
            <span className="muted small">{family.artifactType}</span>
          </h3>
          <div
            className="table-wrap"
            role="region"
            aria-label="Project artifacts table"
            tabIndex={0}
          >
            <table className="table">
              <thead>
                <tr>
                  <th>Version</th>
                  <th>Status</th>
                  <th>Content hash</th>
                  <th>Bytes</th>
                  <th>Producing run</th>
                  <th>Created</th>
                </tr>
              </thead>
              <tbody>
                {family.versions.map((version) => (
                  <tr key={version.version}>
                    <td>
                      <button
                        type="button"
                        onClick={() =>
                          onVersionSelect({
                            projectId,
                            artifactId: version.artifactId,
                            version: version.version,
                          })
                        }
                      >
                        Version {version.version}
                      </button>
                    </td>
                    <td>
                      <StatusBadge status={version.status} />
                    </td>
                    <td className="muted">
                      {version.contentHash ? version.contentHash.slice(0, 12) : '—'}
                    </td>
                    <td className="muted">{version.byteLength}</td>
                    <td>
                      {version.runId ? (
                        <Link to={`/runs/${version.runId}`}>{version.runId}</Link>
                      ) : (
                        <span className="muted">—</span>
                      )}
                    </td>
                    <td className="muted">{when(version.createdAt)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </section>
      ))}

      {selected && (
        <section
          ref={detailRef}
          className="project-artifact-detail"
          role="region"
          aria-label="Artifact detail"
          tabIndex={-1}
        >
          <ArtifactDetail
            key={`${projectId}:${selected.artifactId}:${selected.version}`}
            projectId={projectId}
            selected={selected}
            onSelect={onSelect}
            versions={
              families.find((family) => family.artifactId === selected.artifactId)
                ?.versions ?? []
            }
            actor={actor}
            scopes={scopes}
            permissions={permissions}
            onReviewChanged={onReviewChanged}
          />
        </section>
      )}
    </section>
  );
}
