import { useEffect, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import {
  api,
  type ArtifactDiff,
  type ArtifactFamily,
  type ArtifactVersionDetail,
  type ProjectApproval,
  type ProjectDetail,
  type WorkflowRunSummary,
} from '../api/client';
import { ApiError } from '../api/client';
import { StatusBadge } from '../components/StatusBadge';
import { errorMessage, when } from '../lib/format';

function Age(seconds: number) {
  if (seconds < 60) {
    return `${seconds} s`;
  }
  if (seconds < 3600) {
    return `${Math.floor(seconds / 60)} min`;
  }
  if (seconds < 86400) {
    return `${Math.floor(seconds / 3600)} h`;
  }
  return `${Math.floor(seconds / 86400)} d`;
}

// The server pages artifact versions only. An upload rides on the first page
// and must not move the offset, or the next page skips a version.
function VersionCount(families: ArtifactFamily[]) {
  return families
    .filter((family) => family.artifactType !== 'upload')
    .reduce((sum, family) => sum + family.versions.length, 0);
}

function ShownCount(families: ArtifactFamily[]) {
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
  const [approvals, setApprovals] = useState<ProjectApproval[]>([]);
  const [archiveError, setArchiveError] = useState<{
    message: string;
    runIds: string[];
  } | null>(null);
  const [projectBusy, setProjectBusy] = useState(false);
  const [canAdmin, setCanAdmin] = useState(false);
  const [exportBusy, setExportBusy] = useState(false);
  const [exportError, setExportError] = useState<string | null>(null);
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
      api.listProjectApprovals(projectId),
    ])
      .then(([projectDetail, projectRuns, artifactPage, queue]) => {
        if (!active) {
          return;
        }
        setProject(projectDetail);
        setRuns(projectRuns);
        setApprovals(queue);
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
    api
      .me()
      .then((identity) => {
        if (active) {
          setCanAdmin(identity.scopes.includes('admin'));
        }
      })
      .catch(() => {
        // Keep admin actions hidden when the session cannot be read.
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

  const exportProject = async () => {
    setExportBusy(true);
    setExportError(null);
    try {
      const file = await api.createExport(projectId);
      const link = document.createElement('a');
      link.href = file.downloadUrl;
      link.download = file.fileName;
      link.click();
    } catch (cause) {
      setExportError(errorMessage(cause));
    } finally {
      setExportBusy(false);
    }
  };

  const changeStatus = async (archiving: boolean) => {
    setProjectBusy(true);
    setArchiveError(null);
    try {
      setProject(
        archiving
          ? await api.archiveProject(projectId)
          : await api.restoreProject(projectId),
      );
    } catch (cause) {
      setArchiveError({
        message: errorMessage(cause),
        runIds: cause instanceof ApiError ? cause.blockingRunIds : [],
      });
    } finally {
      setProjectBusy(false);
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

      {project && (
        <section className="project-policy">
          {canAdmin &&
            (project.status === 'active' ? (
              <button
                type="button"
                disabled={projectBusy}
                onClick={() => void changeStatus(true)}
              >
                Archive project
              </button>
            ) : (
              <button
                type="button"
                disabled={projectBusy}
                onClick={() => void changeStatus(false)}
              >
                Restore project
              </button>
            ))}
          <button
            type="button"
            disabled={exportBusy || project?.status !== 'active'}
            onClick={() => void exportProject()}
          >
            Export project
          </button>
          <p className="muted small">
            Archive keeps every run and artifact. StoryForge does not hard delete
            projects, and an active run blocks an archive.
          </p>
          {exportError && (
            <p className="error" role="alert">
              {exportError}
            </p>
          )}
          {archiveError && (
            <p className="error" role="alert">
              {archiveError.message}{' '}
              {archiveError.runIds.map((runId) => (
                <Link key={runId} to={`/runs/${runId}`}>
                  {runId}{' '}
                </Link>
              ))}
            </p>
          )}
        </section>
      )}

      <h2>Review</h2>
      {project?.settings &&
        (project.settings.requireApproval !== undefined ||
          project.settings.reviewer) && (
          <p className="muted small">
            Project review preference:{' '}
            {project.settings.requireApproval
              ? 'approval required'
              : 'no approval required'}
            {project.settings.reviewer
              ? ` · reviewer ${project.settings.reviewer}`
              : ''}
            . Package approval steps still apply.
          </p>
        )}
      {approvals.length === 0 ? (
        <p className="muted">No approvals are waiting.</p>
      ) : (
        <>
          <p className="muted small">
            {approvals.length} pending approval
            {approvals.length === 1 ? '' : 's'}, oldest first.
          </p>
          <ul className="review-queue">
            {approvals.map((approval) => (
              <li key={`${approval.runId}:${approval.stepId}:${approval.attempt}`}>
                <Link to={approval.runLink}>{approval.runId}</Link>
                {' · step '}
                <code>{approval.stepId}</code>
                {' · attempt '}
                {approval.attempt}
                {' · waiting '}
                {Age(approval.ageSeconds)}
              </li>
            ))}
          </ul>
        </>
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
          Showing {ShownCount(artifacts)} of {artifactTotal} artifact versions.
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
            {family.versions[0]?.fileName ?? family.artifactId}{' '}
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
        </section>
      ))}

      {detail && (
        <section className="artifact-detail">
          <h3>
            {detail.artifactId}@{detail.version}
          </h3>
          <p className="muted small">
            {detail.fileName ? `${detail.fileName} · ` : ''}
            {detail.artifactType} · {detail.mediaType} · {detail.byteLength} bytes ·{' '}
            created {when(detail.createdAt)}
            {detail.runId && (
              <>
                {' '}· run <Link to={`/runs/${detail.runId}`}>{detail.runId}</Link>
              </>
            )}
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
