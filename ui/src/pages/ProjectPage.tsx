import { useEffect, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import {
  api,
  type ArtifactDiff,
  type ArtifactFamily,
  type ArtifactVersionDetail,
  type ProjectDetail,
  type WorkflowRunSummary,
} from '../api/client';
import { StatusBadge } from '../components/StatusBadge';
import { errorMessage, when } from '../lib/format';

function VersionCount(families: ArtifactFamily[]) {
  return families.reduce((sum, family) => sum + family.versions.length, 0);
}

function MergeFamilies(
  current: ArtifactFamily[],
  next: ArtifactFamily[],
): ArtifactFamily[] {
  const merged = new Map(
    current.map((family) => [family.artifactId, { ...family, versions: [...family.versions] }]),
  );
  for (const family of next) {
    const existing = merged.get(family.artifactId);
    if (!existing) {
      merged.set(family.artifactId, family);
      continue;
    }
    const known = new Set(existing.versions.map((version) => version.version));
    for (const version of family.versions) {
      if (!known.has(version.version)) {
        existing.versions.push(version);
      }
    }
    existing.versions.sort((left, right) => left.version - right.version);
  }
  return [...merged.values()];
}

export function ProjectPage() {
  const { projectId = '' } = useParams();
  const [project, setProject] = useState<ProjectDetail | null>(null);
  const [runs, setRuns] = useState<WorkflowRunSummary[]>([]);
  const [artifacts, setArtifacts] = useState<ArtifactFamily[]>([]);
  const [artifactOffset, setArtifactOffset] = useState(0);
  const [artifactTotal, setArtifactTotal] = useState(0);
  const [artifactHasMore, setArtifactHasMore] = useState(false);
  const [selected, setSelected] = useState<{
    artifactId: string;
    version: number;
  } | null>(null);
  const [detail, setDetail] = useState<ArtifactVersionDetail | null>(null);
  const [preview, setPreview] = useState<string | null>(null);
  const [diff, setDiff] = useState<ArtifactDiff | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [artifactError, setArtifactError] = useState<string | null>(null);
  const [diffError, setDiffError] = useState<string | null>(null);

  useEffect(() => {
    let active = true;
    Promise.all([
      api.getProject(projectId),
      api.listProjectRuns(projectId),
      api.listProjectArtifacts(projectId),
    ])
      .then(([projectDetail, projectRuns, artifactPage]) => {
        if (!active) {
          return;
        }
        setProject(projectDetail);
        setRuns(projectRuns);
        setArtifacts(artifactPage.families);
        setArtifactOffset(artifactPage.offset + VersionCount(artifactPage.families));
        setArtifactTotal(artifactPage.total);
        setArtifactHasMore(artifactPage.hasMore);
      })
      .catch((cause) => {
        if (active) {
          setError(errorMessage(cause));
        }
      });
    return () => {
      active = false;
    };
  }, [projectId]);

  useEffect(() => {
    if (!selected) {
      return;
    }

    let active = true;
    api
      .getArtifactVersion(projectId, selected.artifactId, selected.version)
      .then((version) => {
        if (active) {
          setDetail(version);
          setDiff(null);
          setDiffError(null);
        }
      })
      .catch((cause) => {
        if (active) {
          setArtifactError(errorMessage(cause));
        }
      });
    return () => {
      active = false;
    };
  }, [projectId, selected]);

  useEffect(() => {
    const link = detail?.contentLink;
    if (
      !detail ||
      !link ||
      !(
        detail.mediaType.startsWith('application/json') ||
        detail.mediaType.startsWith('text/')
      )
    ) {
      setPreview(null);
      return;
    }

    let active = true;
    fetch(link)
      .then(async (response) => (response.ok ? response.text() : null))
      .then((text) => {
        if (active) {
          setPreview(text);
        }
      })
      .catch(() => {
        if (active) {
          setPreview(null);
        }
      });
    return () => {
      active = false;
    };
  }, [detail]);

  const loadOlderArtifacts = async () => {
    try {
      const page = await api.listProjectArtifacts(projectId, 200, artifactOffset);
      setArtifacts((current) => MergeFamilies(current, page.families));
      setArtifactOffset(page.offset + VersionCount(page.families));
      setArtifactTotal(page.total);
      setArtifactHasMore(page.hasMore);
      setArtifactError(null);
    } catch (cause) {
      setArtifactError(errorMessage(cause));
    }
  };

  const compare = async () => {
    if (!detail) {
      return;
    }

    try {
      setDiff(await api.getArtifactDiff(projectId, detail.artifactId, detail.version));
      setDiffError(null);
    } catch (cause) {
      setDiffError(errorMessage(cause));
    }
  };

  return (
    <section className="page">
      <header className="page-header">
        <div>
          <p className="muted">
            <Link to="/projects">Projects</Link>
          </p>
          <h1>{project?.name ?? 'Project'}</h1>
          {project?.description && <p>{project.description}</p>}
        </div>
        {project && <StatusBadge status={project.status} />}
      </header>

      {error && <p className="error" role="alert">{error}</p>}

      {project && (
        <p className="muted small">
          Created {when(project.createdAt)} · Updated {when(project.updatedAt)}
        </p>
      )}

      <h2>Runs</h2>
      <table className="table">
        <thead>
          <tr>
            <th>Status</th>
            <th>Workflow</th>
            <th>Run</th>
            <th>Updated</th>
          </tr>
        </thead>
        <tbody>
          {runs.map((run) => (
            <tr key={run.runId}>
              <td>
                <StatusBadge status={run.status} />
              </td>
              <td>
                {run.workflowId}@{run.workflowVersion}
              </td>
              <td>
                <Link to={`/runs/${run.runId}`}>{run.runId}</Link>
              </td>
              <td className="muted">{when(run.updatedAt)}</td>
            </tr>
          ))}
          {runs.length === 0 && (
            <tr>
              <td colSpan={4} className="muted">
                No runs in this project yet.{' '}
                <Link to={`/?project=${encodeURIComponent(projectId)}`}>
                  Start one from the workflow catalog
                </Link>
                .
              </td>
            </tr>
          )}
        </tbody>
      </table>

      <h2>Artifacts</h2>
      {artifactError && <p className="error" role="alert">{artifactError}</p>}
      {artifacts.length === 0 && (
        <p className="muted">
          No artifacts yet.{' '}
          <Link to={`/?project=${encodeURIComponent(projectId)}`}>
            Run a workflow
          </Link>{' '}
          to produce one.
        </p>
      )}
      {artifacts.length > 0 && (
        <p className="muted small">
          Showing {VersionCount(artifacts)} of {artifactTotal} artifact versions.
          {artifactHasMore && (
            <>
              {' '}
              <button type="button" onClick={() => void loadOlderArtifacts()}>
                Load older versions
              </button>
            </>
          )}
        </p>
      )}
      {artifacts.map((family) => (
        <section key={family.artifactId} className="artifact-family">
          <h3>
            {family.artifactId}{' '}
            <span className="muted small">{family.artifactType}</span>
          </h3>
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
                      onClick={() => {
                        setArtifactError(null);
                        setSelected({
                          artifactId: version.artifactId,
                          version: version.version,
                        });
                      }}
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
                    <Link to={`/runs/${version.runId}`}>{version.runId}</Link>
                  </td>
                  <td className="muted">{when(version.createdAt)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </section>
      ))}

      {detail && (
        <section className="artifact-detail">
          <h3>
            {detail.artifactId}@{detail.version}
          </h3>
          <p className="muted small">
            {detail.artifactType} · {detail.mediaType} · {detail.byteLength} bytes ·{' '}
            created {when(detail.createdAt)} · run{' '}
            <Link to={`/runs/${detail.runId}`}>{detail.runId}</Link>
          </p>
          <p className="muted small">
            Content hash {detail.contentHash ?? '—'}
          </p>
          {preview !== null && (
            <pre className="artifact-preview">{preview}</pre>
          )}

          <p>
            <strong>Parent:</strong>{' '}
            {detail.parents.length === 0 ? (
              <span className="muted">
                This is the first version, so it has no parent.
              </span>
            ) : (
              detail.parents.map((parent) => (
                <button
                  key={`${parent.artifactId}@${parent.version}`}
                  type="button"
                  onClick={() =>
                    setSelected({
                      artifactId: parent.artifactId,
                      version: parent.version,
                    })
                  }
                >
                  {parent.artifactId}@{parent.version}
                </button>
              ))
            )}
          </p>
          <p>
            <strong>Children:</strong>{' '}
            {detail.children.length === 0 ? (
              <span className="muted">None yet.</span>
            ) : (
              detail.children.map((child) => (
                <button
                  key={`${child.artifactId}@${child.version}`}
                  type="button"
                  onClick={() =>
                    setSelected({
                      artifactId: child.artifactId,
                      version: child.version,
                    })
                  }
                >
                  {child.artifactId}@{child.version}
                </button>
              ))
            )}
          </p>

          {detail.parents.length > 0 && (
            <button type="button" onClick={() => void compare()}>
              Compare with parent
            </button>
          )}
          {diffError && <p className="error" role="alert">{diffError}</p>}
          {diff && (
            <table className="table">
              <thead>
                <tr>
                  <th>Path</th>
                  <th>Before</th>
                  <th>After</th>
                </tr>
              </thead>
              <tbody>
                {diff.changes.map((change) => (
                  <tr key={change.path}>
                    <td>
                      <code>{change.path}</code>
                    </td>
                    <td className="muted">{change.before ?? '—'}</td>
                    <td>{change.after ?? '—'}</td>
                  </tr>
                ))}
                {diff.changes.length === 0 && (
                  <tr>
                    <td colSpan={3} className="muted">
                      No changes against the parent.
                    </td>
                  </tr>
                )}
              </tbody>
            </table>
          )}
        </section>
      )}
    </section>
  );
}
