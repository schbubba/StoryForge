import { useEffect, useRef, useState } from 'react';
import { useParams } from 'react-router-dom';
import {
  api,
  type ArtifactFamily,
  type ProjectApproval,
  type ProjectDetail,
  type UploadResult,
  type WorkflowRunSummary,
} from '../api/client';
import type { ArtifactSelection } from '../components/ArtifactDetail';
import {
  ErrorNotice,
  LoadingState,
  errorState,
  type ErrorState,
} from '../components/Feedback';
import { PageHeader } from '../components/PageHeader';
import { ProjectApprovalsSection } from '../components/ProjectApprovalsSection';
import { ProjectArtifactsSection } from '../components/ProjectArtifactsSection';
import { ProjectConnectionsPanel } from '../components/ProjectConnectionsPanel';
import { ProjectDeliverables } from '../components/ProjectDeliverables';
import { ProjectExportPanel } from '../components/ProjectExportPanel';
import { ProjectOverviewSection } from '../components/ProjectOverviewSection';
import { ProjectQaPanel } from '../components/ProjectQaPanel';
import { ProjectReportsPanel } from '../components/reporting/ProjectReportsPanel';
import { ProjectRunsSection } from '../components/ProjectRunsSection';
import { ProjectUploads } from '../components/ProjectUploads';
import { SectionNav } from '../components/SectionNav';
import { RelatedOperations } from './operations/shared';
import { StatusBadge } from '../components/StatusBadge';
import {
  artifactVersionCount,
  loadProjectFamilies,
  loadProjectFamilyPages,
  mergeArtifactFamilies,
} from '../lib/artifactFamilies';
import { loadProjectRuns } from '../lib/projectRuns';
import { uploadFamilyFromResult } from '../lib/projectUploads';
import { SessionPermissionsBoundary } from '../lib/sessionPermissions';

export function ProjectPage() {
  const { projectId = '' } = useParams();
  return (
    <SessionPermissionsBoundary>
      <ProjectPageContent key={projectId} projectId={projectId} />
    </SessionPermissionsBoundary>
  );
}

function ProjectPageContent({ projectId }: { projectId: string }) {
  const [project, setProject] = useState<ProjectDetail | null>(null);
  const [etag, setEtag] = useState<string | null>(null);
  const [runs, setRuns] = useState<WorkflowRunSummary[]>([]);
  const [approvals, setApprovals] = useState<ProjectApproval[]>([]);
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
    void loadProject();
    return () => {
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

  const onProjectChange = (
    nextProject: ProjectDetail,
    nextEtag: string | null,
  ) => {
    setProject(nextProject);
    setEtag(nextEtag);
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
          <RelatedOperations targetType="project" targetId={projectId} />
          <SectionNav
            label="Project sections"
            items={[
              { id: 'project-overview', label: 'Overview' },
              { id: 'project-connections', label: 'Connections' },
              { id: 'project-uploads', label: 'Uploads' },
              { id: 'project-runs', label: 'Runs' },
              { id: 'project-approvals', label: 'Approvals' },
              { id: 'project-deliverables', label: 'Deliverables' },
              { id: 'project-export-heading', label: 'Export' },
              { id: 'project-qa', label: 'QA review' },
              { id: 'project-reports', label: 'Reports' },
              { id: 'project-artifacts', label: 'Artifacts' },
            ]}
          />

          <ProjectOverviewSection
            projectId={projectId}
            project={project}
            etag={etag}
            onProjectChange={onProjectChange}
            onReload={() => void loadProject()}
          />

          <section
            className="card project-section"
            aria-labelledby="project-connections"
          >
            <h2 id="project-connections" tabIndex={-1}>
              Connections
            </h2>
            <p className="muted small">
              Grant service connections to this project and choose its default
              connection for each service kind.
            </p>
            <ProjectConnectionsPanel projectId={projectId} />
          </section>

          <section className="card project-section" aria-labelledby="project-uploads">
            <h2 id="project-uploads" tabIndex={-1}>
              Uploads
            </h2>
            <ProjectUploads
              projectId={projectId}
              uploads={uploads}
              canUseInRuns={project.status === 'active'}
              onUploaded={onUploaded}
            />
          </section>

          <ProjectRunsSection projectId={projectId} runs={runs} />

          <ProjectApprovalsSection project={project} approvals={approvals} />

          <section
            className="card project-section"
            aria-labelledby="project-deliverables"
          >
            <h2 id="project-deliverables" tabIndex={-1}>
              Deliverables
            </h2>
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
            refreshToken={qaRefresh}
          />

          <ProjectQaPanel projectId={projectId} refreshToken={qaRefresh} />

          <section
            className="card project-section"
            aria-labelledby="project-reports"
          >
            <h2 id="project-reports" tabIndex={-1}>
              Reports
            </h2>
            <p className="muted small">
              Choose a published project report definition, preview allowed
              data, start generation, and track jobs, downloads, lineage and
              version comparisons.
            </p>
            <ProjectReportsPanel
              projectId={projectId}
              projectOrganizationId={project.organizationId}
            />
          </section>

          <ProjectArtifactsSection
            projectId={projectId}
            families={artifacts}
            runFamilies={runFamilies}
            runArtifactTotal={runArtifactTotal}
            hasMore={artifactHasMore}
            pageBusy={artifactPageBusy}
            error={artifactError}
            selected={selected}
            onSelect={setSelected}
            onVersionSelect={(selection) => {
              setArtifactError(null);
              setSelected(selection);
            }}
            onLoadOlder={() => void loadOlderArtifacts()}
            onReviewChanged={() => {
              setQaRefresh((value) => value + 1);
              void refreshArtifacts();
            }}
          />
        </>
      )}
    </section>
  );
}
