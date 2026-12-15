import { useEffect, useRef, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import {
  api,
  type ArtifactFamily,
  type ProjectApproval,
  type ProjectDetail,
  type WorkflowRunSummary,
} from '../api/client';
import { ArtifactDetail, type ArtifactSelection } from '../components/ArtifactDetail';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
  errorState,
  type ErrorState,
} from '../components/Feedback';
import { PageHeader } from '../components/PageHeader';
import { ProjectActions } from '../components/ProjectActions';
import { StatusBadge } from '../components/StatusBadge';
import { when } from '../lib/format';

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
  return <ProjectPageContent key={projectId} projectId={projectId} />;
}

function ProjectPageContent({ projectId }: { projectId: string }) {
  const [project, setProject] = useState<ProjectDetail | null>(null);
  const [runs, setRuns] = useState<WorkflowRunSummary[]>([]);
  const [approvals, setApprovals] = useState<ProjectApproval[]>([]);
  const [scopes, setScopes] = useState<string[] | null>(null);
  const [artifacts, setArtifacts] = useState<ArtifactFamily[]>([]);
  const [artifactOffset, setArtifactOffset] = useState(0);
  const [artifactTotal, setArtifactTotal] = useState(0);
  const [artifactHasMore, setArtifactHasMore] = useState(false);
  const [selected, setSelected] = useState<ArtifactSelection | null>(null);
  const [loading, setLoading] = useState(true);
  const [artifactPageBusy, setArtifactPageBusy] = useState(false);
  const [error, setError] = useState<ErrorState | null>(null);
  const [artifactError, setArtifactError] = useState<ErrorState | null>(null);
  const loadRequest = useRef(0);
  const alive = useRef(true);

  const loadProject = async () => {
    if (!alive.current) {
      return;
    }
    const request = ++loadRequest.current;
    setLoading(true);
    setError(null);
    try {
      const [projectDetail, projectRuns, artifactPage, queue] = await Promise.all([
        api.getProject(projectId),
        api.listProjectRuns(projectId),
        api.listProjectArtifacts(projectId),
        api.listProjectApprovals(projectId),
      ]);
      if (!alive.current || request !== loadRequest.current) {
        return;
      }
      setProject(projectDetail);
      setRuns(projectRuns);
      setApprovals(queue);
      setArtifacts(artifactPage.families);
      setArtifactOffset(artifactPage.offset + VersionCount(artifactPage.families));
      setArtifactTotal(artifactPage.total);
      setArtifactHasMore(artifactPage.hasMore);
    } catch (cause) {
      if (alive.current && request === loadRequest.current) {
        setError(errorState(cause, () => void loadProject()));
      }
    } finally {
      if (alive.current && request === loadRequest.current) {
        setLoading(false);
      }
    }
  };

  useEffect(() => {
    alive.current = true;
    let active = true;
    void loadProject();
    api
      .me()
      .then((identity) => {
        if (active) {
          setScopes(Array.isArray(identity.scopes) ? identity.scopes : null);
        }
      })
      .catch(() => {
        // Keep admin actions hidden when the session cannot be read.
      });
    return () => {
      active = false;
      alive.current = false;
      loadRequest.current += 1;
    };
  }, []);

  const loadOlderArtifacts = async () => {
    if (!alive.current) {
      return;
    }
    setArtifactPageBusy(true);
    setArtifactError(null);
    try {
      const page = await api.listProjectArtifacts(projectId, 200, artifactOffset);
      if (!alive.current) {
        return;
      }
      setArtifacts((current) => MergeFamilies(current, page.families));
      setArtifactOffset(page.offset + VersionCount(page.families));
      setArtifactTotal(page.total);
      setArtifactHasMore(page.hasMore);
    } catch (cause) {
      if (alive.current) {
        setArtifactError(errorState(cause, () => void loadOlderArtifacts()));
      }
    } finally {
      if (alive.current) {
        setArtifactPageBusy(false);
      }
    }
  };

  return (
    <section className="page">
      <PageHeader
        back={{ to: '/projects', label: 'Projects' }}
        title={project?.name ?? 'Project'}
        description={project?.description}
        actions={project ? <StatusBadge status={project.status} /> : undefined}
      />

      {error !== null && <ErrorNotice error={error} />}

      {loading && !project && error === null && (
        <LoadingState label="Loading project…" />
      )}

      {project && (
        <p className="muted small">
          Created {when(project.createdAt)} · Updated {when(project.updatedAt)}
        </p>
      )}

      {project && (
        <ProjectActions
          projectId={projectId}
          project={project}
          scopes={scopes}
          onProjectChange={setProject}
        />
      )}

      {project && (
        <>
          <h2>Review</h2>
          {project.settings &&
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
            <EmptyState>No approvals are waiting.</EmptyState>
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
          {runs.length === 0 ? (
            <EmptyState>
              No runs in this project yet.{' '}
              <Link to={`/?project=${encodeURIComponent(projectId)}`}>
                Start one from the workflow catalog
              </Link>
              .
            </EmptyState>
          ) : (
            <div className="table-wrap">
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
                </tbody>
              </table>
            </div>
          )}

          <h2>Artifacts</h2>
          {artifactError !== null && <ErrorNotice error={artifactError} />}
          {artifacts.length === 0 && (
            <EmptyState>
              No artifacts yet.{' '}
              <Link to={`/?project=${encodeURIComponent(projectId)}`}>
                Run a workflow
              </Link>{' '}
              to produce one.
            </EmptyState>
          )}
          {artifacts.length > 0 && (
            <p className="muted small">
              Showing {ShownCount(artifacts)} of {artifactTotal} artifact versions.
              {artifactHasMore && (
                <>
                  {' '}
                  <BusyButton
                    busy={artifactPageBusy}
                    busyLabel="Loading older versions…"
                    onClick={() => void loadOlderArtifacts()}
                  >
                    Load older versions
                  </BusyButton>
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
              <div className="table-wrap">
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
                                projectId,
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
              </div>
            </section>
          ))}

          {selected && (
            <ArtifactDetail
              key={`${projectId}:${selected.artifactId}:${selected.version}`}
              projectId={projectId}
              selected={selected}
              onSelect={setSelected}
            />
          )}
        </>
      )}
    </section>
  );
}
