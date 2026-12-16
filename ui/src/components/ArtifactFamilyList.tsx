import { Link } from 'react-router-dom';
import type { ArtifactFamily } from '../api/client';
import {
  artifactHasRunSource,
  familyDisplayName,
  filterArtifactFamilies,
  previousFamilyVersion,
} from '../lib/artifacts';
import { formatBytes, when } from '../lib/format';
import type { ArtifactSelection } from './ArtifactDetail';
import { EmptyState } from './Feedback';
import { StatusBadge } from './StatusBadge';

function VisibleVersionCount(families: ArtifactFamily[]) {
  return families.reduce((sum, family) => sum + family.versions.length, 0);
}

interface ArtifactFamilyListProps {
  families: ArtifactFamily[];
  projectId: string;
  query: string;
  selectedArtifact: string;
  selectedVersion: number;
  onSelectVersion: (
    selection: ArtifactSelection,
    compare?: number | null,
  ) => void;
}

export function ArtifactFamilyList({
  families,
  projectId,
  query,
  selectedArtifact,
  selectedVersion,
  onSelectVersion,
}: ArtifactFamilyListProps) {
  const visibleFamilies = filterArtifactFamilies(families, query);
  const allVersionCount = VisibleVersionCount(families);
  const visibleVersionCount = VisibleVersionCount(visibleFamilies);
  const hasSelection =
    Boolean(selectedArtifact) &&
    Number.isFinite(selectedVersion) &&
    selectedVersion > 0;

  return (
    <section
      className="card artifacts-list"
      aria-labelledby="artifact-results-heading"
    >
      <h2 id="artifact-results-heading">Artifact families</h2>
      <p className="muted small">
        {query
          ? `${visibleVersionCount} matching version${
              visibleVersionCount === 1 ? '' : 's'
            } of ${allVersionCount}.`
          : `${families.length} famil${
              families.length === 1 ? 'y' : 'ies'
            }, ${allVersionCount} version${allVersionCount === 1 ? '' : 's'}.`}
      </p>
      {visibleFamilies.length === 0 ? (
        <EmptyState>No artifacts match this search.</EmptyState>
      ) : (
        <ul className="artifact-browser-list">
          {visibleFamilies.map((family) => {
            const displayName = familyDisplayName(family);
            return (
              <li key={family.artifactId} className="artifact-browser-family">
                <div className="artifact-family-title">
                  <strong>{displayName}</strong>
                  {displayName !== family.artifactId && (
                    <code>{family.artifactId}</code>
                  )}
                  <span className="muted small">{family.artifactType}</span>
                </div>
                <ul className="artifact-version-list">
                  {family.versions.map((version) => {
                    const isSelected =
                      hasSelection &&
                      selectedArtifact === version.artifactId &&
                      selectedVersion === version.version;
                    const compareWith = previousFamilyVersion(
                      family.versions,
                      version.version,
                    );
                    return (
                      <li
                        key={`${version.artifactId}@${version.version}`}
                        className={
                          isSelected
                            ? 'artifact-version-row selected'
                            : 'artifact-version-row'
                        }
                      >
                        <div className="artifact-version-main">
                          <button
                            type="button"
                            className="artifact-version-select"
                            aria-pressed={isSelected}
                            onClick={() =>
                              onSelectVersion({
                                projectId,
                                artifactId: version.artifactId,
                                version: version.version,
                              })
                            }
                          >
                            Version {version.version}
                          </button>
                          <StatusBadge status={version.status} />
                          <span className="muted small">
                            {version.mediaType} ·{' '}
                            {formatBytes(version.byteLength)}
                          </span>
                        </div>
                        <div className="artifact-version-meta">
                          <span className="muted small">
                            {when(version.createdAt)}
                          </span>
                          {artifactHasRunSource(version.artifactType) &&
                            version.runId && (
                              <Link
                                className="small"
                                to={`/runs/${encodeURIComponent(
                                  version.runId,
                                )}`}
                              >
                                Run {version.runId}
                              </Link>
                            )}
                          {compareWith && (
                            <button
                              type="button"
                              className="small"
                              aria-label={`Compare version ${version.version}`}
                              onClick={() =>
                                onSelectVersion(
                                  {
                                    projectId,
                                    artifactId: version.artifactId,
                                    version: version.version,
                                  },
                                  compareWith.version,
                                )
                              }
                            >
                              Compare
                            </button>
                          )}
                        </div>
                      </li>
                    );
                  })}
                </ul>
              </li>
            );
          })}
        </ul>
      )}
    </section>
  );
}
