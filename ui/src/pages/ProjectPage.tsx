import { useEffect, useRef, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import {
  api,
  type ArtifactFamily,
  type ProjectApproval,
  type ProjectDetail,
  type UploadResult,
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
import { ProjectEditForm } from '../components/ProjectEditForm';
import { ProjectDeliverables } from '../components/ProjectDeliverables';
import { ProjectExportPanel } from '../components/ProjectExportPanel';
import { ProjectQaPanel } from '../components/ProjectQaPanel';
import { ProjectUploads } from '../components/ProjectUploads';
import { StatusBadge } from '../components/StatusBadge';
import {
  artifactVersionCount,
  loadProjectFamilies,
  loadProjectFamilyPages,
  mergeArtifactFamilies,
} from '../lib/artifactFamilies';
import { when } from '../lib/format';
import { loadProjectRuns } from '../lib/projectRuns';
import { uploadFamilyFromResult } from '../lib/projectUploads';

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

function ShownCount(families: ArtifactFamily[]) {
  return families.reduce((sum, family) => sum + family.versions.length, 0);
}

export function ProjectPage() {
  const { projectId = '' } = useParams();
  return <ProjectPageContent key={projectId} projectId={projectId} />;
}

function ProjectPageContent({ projectId }: { projectId: string }) {
  const [project, setProject] = useState<ProjectDetail | null>(null);
  const [etag, setEtag] = useState<string | null>(null);
  const [runs, setRuns] = useState<WorkflowRunSummary[]>([]);
  const [approvals, setApprovals] = useState<ProjectApproval[]>([]);
  const [scopes, setScopes] = useState<string[] | null>(null);
  const [actor, setActor] = useState<string | null>(null);
  const [qaRefresh, setQaRefresh] = useState(0);
  const [artifacts, setArtifacts] = useState<ArtifactFamily[]>([]);
  const [allArtifacts, setAllArtifacts] = useState<ArtifactFamily[]>([]);
  const [artifactOffset, setArtifactOffset] = useState(0);
  const [artifactTotal, setArtifactTotal] = useState(0);
  const [artifactHasMore, setArtifactHasMore] = useState(false);
  const [selected, setSelected] = useState<ArtifactSelection | null>(null);
  const [loading, setLoading] = useState(true);
  const [artifactPageBusy, setArtifactPageBusy] = useState(false);
  const [error, setError] = useState<ErrorState | null>(null);
  const [artifactError, setArtifactError] = useState<ErrorState | null>(null);
  const loadRequest = useRef(0);
  const artifactListRequest = useRef(0);
  const alive = useRef(true);
  const artifactsRef = useRef(artifacts);
  artifactsRef.current = artifacts;

  const loadProject = async () => {
    if (!alive.current) {
      return;
    }
    const request = ++loadRequest.current;
    artifactListRequest.current += 1;
    setLoading(true);
    setError(null);
    try {
      const [projectDetail, projectRuns, artifactPages, queue] = await Promise.all([
        api.getProject(projectId),
        loadProjectRuns(projectId),
        loadProjectFamilyPages(projectId),
        api.listProjectApprovals(projectId),
      ]);
      if (!alive.current || request !== loadRequest.current) {
        return;
      }
      setProject(projectDetail.project);
      setEtag(projectDetail.etag);
      setRuns(projectRuns);
      setApprovals(queue);
      setArtifacts(artifactPages.firstPage.families);
      setAllArtifacts(artifactPages.families);
      setArtifactOffset(
        artifactPages.firstPage.offset +
          artifactVersionCount(artifactPages.firstPage.families),
      );
      setArtifactTotal(artifactPages.firstPage.total);
      setArtifactHasMore(artifactPages.firstPage.hasMore);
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
          setActor(typeof identity.actor === 'string' ? identity.actor : null);
        }
      })
      .catch(() => {
        // Keep admin and review actions hidden when the session cannot be read.
      });
    return () => {
      active = false;
      alive.current = false;
      loadRequest.current += 1;
      artifactListRequest.current += 1;
    };
  }, []);

  const refreshArtifacts = async () => {
    if (!alive.current) {
      return;
    }
    const request = ++artifactListRequest.current;
    setArtifactError(null);
    try {
      const families = await loadProjectFamilies(projectId);
      if (!alive.current || request !== artifactListRequest.current) {
        return;
      }
      const uploads = families.filter(
        (family) => family.artifactType === 'upload',
      ).length;
      setArtifacts(families);
      setAllArtifacts(families);
      setArtifactOffset(artifactVersionCount(families));
      setArtifactTotal(artifactVersionCount(families) + uploads);
      setArtifactHasMore(false);
    } catch (cause) {
      if (alive.current && request === artifactListRequest.current) {
        setArtifactError(errorState(cause, () => void refreshArtifacts()));
      }
    }
  };

  const loadOlderArtifacts = async () => {
    if (!alive.current) {
      return;
    }
    const request = ++artifactListRequest.current;
    setArtifactPageBusy(true);
    setArtifactError(null);
    try {
      const page = await api.listProjectArtifacts(projectId, 200, artifactOffset);
      if (!alive.current || request !== artifactListRequest.current) {
        return;
      }
      setArtifacts((current) => mergeArtifactFamilies(current, page.families));
      setAllArtifacts((current) => mergeArtifactFamilies(current, page.families));
      setArtifactOffset(page.offset + artifactVersionCount(page.families));
      setArtifactTotal(page.total);
      setArtifactHasMore(page.hasMore);
    } catch (cause) {
      if (alive.current && request === artifactListRequest.current) {
        setArtifactError(errorState(cause, () => void loadOlderArtifacts()));
      }
    } finally {
      if (alive.current) {
        setArtifactPageBusy(false);
      }
    }
  };

  const onUploaded = (result: UploadResult) => {
    const family = uploadFamilyFromResult(result);
    const existed = artifactsRef.current.some(
      (item) => item.artifactId === result.artifactId,
    );
    setArtifacts((current) => [
      family,
      ...current.filter((item) => item.artifactId !== result.artifactId),
    ]);
    setAllArtifacts((current) => [
      family,
      ...current.filter((item) => item.artifactId !== result.artifactId),
    ]);
    if (!existed) {
      setArtifactTotal((total) => total + 1);
    }
  };

  const uploads = artifacts.filter((family) => family.artifactType === 'upload');
  const runFamilies = artifacts.filter((family) => family.artifactType !== 'upload');
  const runArtifactTotal = Math.max(0, artifactTotal - uploads.length);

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
      {loading && project && (
        <LoadingState label="Reloading project…" />
      )}

      {project && (
        <>
          <section className="card project-section" aria-labelledby="project-overview">
            <h2 id="project-overview">Overview</h2>
            <p className="muted small">
              Created {when(project.createdAt)} · Updated {when(project.updatedAt)}
            </p>
            <ProjectEditForm
              projectId={projectId}
              project={project}
              etag={etag}
              scopes={scopes}
              onProjectChange={(nextProject, nextEtag) => {
                setProject(nextProject);
                setEtag(nextEtag);
              }}
              onReload={() => void loadProject()}
            />
            <ProjectActions
              projectId={projectId}
              project={project}
              etag={etag}
              scopes={scopes}
              onProjectChange={(nextProject, nextEtag) => {
                setProject(nextProject);
                setEtag(nextEtag);
              }}
              onReload={() => void loadProject()}
            />
          </section>

          <section className="card project-section" aria-labelledby="project-uploads">
            <h2 id="project-uploads">Uploads</h2>
            <ProjectUploads
              projectId={projectId}
              uploads={uploads}
              scopes={scopes}
              canUseInRuns={project.status === 'active'}
              onUploaded={onUploaded}
            />
          </section>

          <section className="card project-section" aria-labelledby="project-runs">
            <h2 id="project-runs">Runs</h2>
            {runs.length === 0 ? (
              <EmptyState>
                No runs in this project yet.{' '}
                <Link to={`/?project=${encodeURIComponent(projectId)}`}>
                  Start one from the workflow catalog
                </Link>
                .
              </EmptyState>
            ) : (
              <div
                className="table-wrap"
                role="region"
                aria-label="Project runs table"
                tabIndex={0}
              >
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
          </section>

          <section className="card project-section" aria-labelledby="project-approvals">
            <h2 id="project-approvals">Approvals</h2>
            <p className="muted small">
              <Link to="/approvals">Open the approval inbox</Link> to review
              approvals across projects.
            </p>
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
                      {' · '}
                      <Link
                        to={`/approvals?run=${encodeURIComponent(
                          approval.runId,
                        )}&step=${encodeURIComponent(approval.stepId)}`}
                      >
                        Review
                      </Link>
                    </li>
                  ))}
                </ul>
              </>
            )}
          </section>

          <section
            className="card project-section"
            aria-labelledby="project-deliverables"
          >
            <h2 id="project-deliverables">Deliverables</h2>
            <p className="muted small">
              Final outputs declared by the project workflows and the artifact
              versions they produced. Open a version to review it or a run to
              see how it was made.
            </p>
            <ProjectDeliverables
              projectId={projectId}
              runs={runs}
              artifacts={allArtifacts}
            />
          </section>

          <ProjectExportPanel
            projectId={projectId}
            project={project}
            scopes={scopes}
            refreshToken={qaRefresh}
          />

          <ProjectQaPanel
            projectId={projectId}
            scopes={scopes}
            refreshToken={qaRefresh}
          />

          <section className="card project-section" aria-labelledby="project-artifacts">
            <h2 id="project-artifacts">Artifacts</h2>
            <p className="muted small">
              <Link to={`/artifacts?project=${encodeURIComponent(projectId)}`}>
                Open the artifact browser
              </Link>{' '}
              to search, preview media and compare versions.
            </p>
            {artifactError !== null && <ErrorNotice error={artifactError} />}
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
                versions={
                  artifacts.find(
                    (family) => family.artifactId === selected.artifactId,
                  )?.versions ?? []
                }
                actor={actor}
                scopes={scopes}
                onReviewChanged={() => {
                  setQaRefresh((value) => value + 1);
                  void refreshArtifacts();
                }}
              />
            )}
          </section>
        </>
      )}
    </section>
  );
}
