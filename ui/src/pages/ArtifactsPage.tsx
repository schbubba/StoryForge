import { useEffect, useRef, useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import {
  api,
  type ArtifactFamily,
  type ProjectSummary,
} from '../api/client';
import { ArtifactDetail, type ArtifactSelection } from '../components/ArtifactDetail';
import {
  EmptyState,
  ErrorNotice,
  LoadingState,
  errorState,
  type ErrorState,
} from '../components/Feedback';
import { PageHeader } from '../components/PageHeader';
import { StatusBadge } from '../components/StatusBadge';
import { loadProjectFamilies } from '../lib/artifactFamilies';
import {
  artifactHasRunSource,
  familyDisplayName,
  filterArtifactFamilies,
  previousFamilyVersion,
} from '../lib/artifacts';
import { formatBytes, when } from '../lib/format';

function VisibleVersionCount(families: ArtifactFamily[]) {
  return families.reduce((sum, family) => sum + family.versions.length, 0);
}

export function ArtifactsPage() {
  const [searchParams, setSearchParams] = useSearchParams();
  const projectId = searchParams.get('project') ?? '';
  const query = searchParams.get('q') ?? '';
  const selectedArtifact = searchParams.get('artifact') ?? '';
  const selectedVersionText = searchParams.get('version') ?? '';
  const selectedVersion = Number(selectedVersionText);
  const compareText = searchParams.get('compare') ?? '';
  const compareVersion = compareText ? Number(compareText) : null;

  const [projects, setProjects] = useState<ProjectSummary[]>([]);
  const [identity, setIdentity] = useState<{
    actor: string;
    scopes: string[];
  } | null>(null);
  const [projectsLoading, setProjectsLoading] = useState(true);
  const [projectsError, setProjectsError] = useState<ErrorState | null>(null);
  const [families, setFamilies] = useState<ArtifactFamily[]>([]);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<ErrorState | null>(null);
  const alive = useRef(true);
  const projectsRequest = useRef(0);
  const artifactsRequest = useRef(0);

  const loadProjects = async () => {
    if (!alive.current) {
      return;
    }
    const request = ++projectsRequest.current;
    setProjectsLoading(true);
    setProjectsError(null);
    try {
      const list = await api.listProjects(true, 200);
      if (!alive.current || request !== projectsRequest.current) {
        return;
      }
      setProjects(list);
    } catch (cause) {
      if (alive.current && request === projectsRequest.current) {
        setProjectsError(errorState(cause, () => void loadProjects()));
      }
    } finally {
      if (alive.current && request === projectsRequest.current) {
        setProjectsLoading(false);
      }
    }
  };

  const loadFamilies = async (id: string, preserve = false) => {
    if (!alive.current || !id) {
      return;
    }
    const request = ++artifactsRequest.current;
    setLoading(true);
    setError(null);
    if (!preserve) {
      setFamilies([]);
    }
    try {
      const list = await loadProjectFamilies(id);
      if (!alive.current || request !== artifactsRequest.current) {
        return;
      }
      setFamilies(list);
    } catch (cause) {
      if (alive.current && request === artifactsRequest.current) {
        setError(errorState(cause, () => void loadFamilies(id)));
      }
    } finally {
      if (alive.current && request === artifactsRequest.current) {
        setLoading(false);
      }
    }
  };

  useEffect(() => {
    alive.current = true;
    let active = true;
    void loadProjects();
    api
      .me()
      .then((me) => {
        if (active) {
          setIdentity({
            actor: typeof me.actor === 'string' ? me.actor : '',
            scopes: Array.isArray(me.scopes) ? me.scopes : [],
          });
        }
      })
      .catch(() => {
        // Keep review actions unavailable when the session cannot be read.
      });
    return () => {
      active = false;
      alive.current = false;
      projectsRequest.current += 1;
      artifactsRequest.current += 1;
    };
  }, []);

  useEffect(() => {
    if (projectsLoading || projectId || projects.length === 0) {
      return;
    }
    const next = new URLSearchParams(searchParams);
    next.set('project', projects[0].projectId);
    setSearchParams(next, { replace: true });
  }, [projectsLoading, projects, projectId, searchParams, setSearchParams]);

  useEffect(() => {
    if (!projectId) {
      artifactsRequest.current += 1;
      setFamilies([]);
      setLoading(false);
      setError(null);
      return;
    }
    void loadFamilies(projectId);
    return () => {
      artifactsRequest.current += 1;
    };
  }, [projectId]);

  const setQuery = (name: string, value: string) => {
    const next = new URLSearchParams(searchParams);
    if (value) {
      next.set(name, value);
    } else {
      next.delete(name);
    }
    setSearchParams(next, { replace: true });
  };

  const selectVersion = (selection: ArtifactSelection, compare?: number | null) => {
    const next = new URLSearchParams(searchParams);
    next.set('project', selection.projectId);
    next.set('artifact', selection.artifactId);
    next.set('version', String(selection.version));
    if (compare != null) {
      next.set('compare', String(compare));
    } else {
      next.delete('compare');
    }
    setSearchParams(next, { replace: true });
  };

  const setCompareVersion = (version: number | null) => {
    const next = new URLSearchParams(searchParams);
    if (version != null) {
      next.set('compare', String(version));
    } else {
      next.delete('compare');
    }
    setSearchParams(next, { replace: true });
  };

  const visibleFamilies = filterArtifactFamilies(families, query);
  const allVersionCount = VisibleVersionCount(families);
  const visibleVersionCount = VisibleVersionCount(visibleFamilies);
  const selectedFamily = families.find(
    (family) => family.artifactId === selectedArtifact,
  );
  const hasSelection =
    Boolean(selectedArtifact) &&
    Number.isFinite(selectedVersion) &&
    selectedVersion > 0;
  const projectInList = projects.some((project) => project.projectId === projectId);

  return (
    <section className="page">
      <PageHeader
        back={{ to: '/projects', label: 'Projects' }}
        title="Artifacts"
        description="Search artifact families, inspect lineage and provenance, review artifact versions, add ratings and revisions, preview supported content and compare versions."
      />

      {projectsError !== null && <ErrorNotice error={projectsError} />}

      <div className="card artifact-filters" aria-label="Artifact filters">
        <label className="field">
          <span>Project</span>
          <select
            value={projectId}
            onChange={(event) => {
              const next = new URLSearchParams(searchParams);
              if (event.target.value) {
                next.set('project', event.target.value);
              } else {
                next.delete('project');
              }
              next.delete('artifact');
              next.delete('version');
              next.delete('compare');
              setSearchParams(next, { replace: true });
            }}
          >
            <option value="">Select a project</option>
            {projectId && !projectInList && (
              <option value={projectId}>{projectId}</option>
            )}
            {projects.map((project) => (
              <option key={project.projectId} value={project.projectId}>
                {project.name}
                {project.status === 'archived' ? ' (archived)' : ''}
              </option>
            ))}
          </select>
        </label>
        <label className="field">
          <span>Search artifacts</span>
          <input
            type="search"
            value={query}
            placeholder="Name, artifact id, type, media type, run or step"
            onChange={(event) => setQuery('q', event.target.value)}
          />
        </label>
      </div>

      {projectsLoading && projects.length === 0 && !projectId && (
        <LoadingState label="Loading projects…" />
      )}
      {!projectsLoading && projects.length === 0 && projectsError === null && (
        <EmptyState>
          No projects yet.{' '}
          <Link to="/projects">Create a project</Link> to produce artifacts.
        </EmptyState>
      )}
      {!projectId && projects.length > 0 && (
        <EmptyState>Select a project to browse its artifacts.</EmptyState>
      )}

      {projectId && error !== null && <ErrorNotice error={error} />}
      {projectId && loading && families.length === 0 && error === null && (
        <LoadingState label="Loading artifacts…" />
      )}

      {projectId && !loading && error === null && families.length === 0 && (
        <EmptyState>
          No artifacts in this project yet.{' '}
          <Link to={`/?project=${encodeURIComponent(projectId)}`}>
            Start a workflow
          </Link>{' '}
          to produce one.
        </EmptyState>
      )}

      {projectId && families.length > 0 && (
        <div className="artifacts-layout">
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
                  }, ${allVersionCount} version${
                    allVersionCount === 1 ? '' : 's'
                  }.`}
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
                                    selectVersion({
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
                                      selectVersion(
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

          <div className="artifacts-detail-pane">
            {hasSelection ? (
              <section className="card artifact-browser-detail">
                <ArtifactDetail
                  key={`${projectId}:${selectedArtifact}:${selectedVersion}`}
                  projectId={projectId}
                  selected={{
                    projectId,
                    artifactId: selectedArtifact,
                    version: selectedVersion,
                  }}
                  onSelect={(selection) => selectVersion(selection)}
                  versions={selectedFamily?.versions ?? []}
                  compareVersion={compareVersion}
                  autoCompare={compareVersion !== null}
                  onCompareVersionChange={setCompareVersion}
                  actor={identity?.actor ?? null}
                  scopes={identity?.scopes ?? null}
                  onReviewChanged={() => void loadFamilies(projectId, true)}
                />
              </section>
            ) : (
              <section className="card artifact-browser-placeholder">
                <p className="muted">
                  Select an artifact version to inspect its lineage, preview
                  supported content and compare versions.
                </p>
              </section>
            )}
          </div>
        </div>
      )}
    </section>
  );
}
