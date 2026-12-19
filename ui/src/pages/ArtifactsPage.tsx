import { useEffect, useRef, useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import {
  api,
  type ArtifactFamily,
  type ProjectSummary,
} from '../api/client';
import type { ArtifactSelection } from '../components/ArtifactDetail';
import { ArtifactDetailPane } from '../components/ArtifactDetailPane';
import { ArtifactFamilyList } from '../components/ArtifactFamilyList';
import { ArtifactFilters } from '../components/ArtifactFilters';
import {
  EmptyState,
  ErrorNotice,
  LoadingState,
  errorState,
  type ErrorState,
} from '../components/Feedback';
import { PageHeader } from '../components/PageHeader';
import { loadProjectFamilies } from '../lib/artifactFamilies';
import { focusDetailElement } from '../lib/detailFocus';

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
    permissions: string[] | null;
  } | null>(null);
  const [projectsLoading, setProjectsLoading] = useState(true);
  const [projectsError, setProjectsError] = useState<ErrorState | null>(null);
  const [families, setFamilies] = useState<ArtifactFamily[]>([]);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<ErrorState | null>(null);
  const [selectionRequest, setSelectionRequest] = useState(0);
  const alive = useRef(true);
  const projectsRequest = useRef(0);
  const artifactsRequest = useRef(0);
  const detailRef = useRef<HTMLElement>(null);
  const handledSelectionRequest = useRef(0);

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
            permissions: Array.isArray(me.permissions) ? me.permissions : null,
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

  const setProject = (nextProjectId: string) => {
    const next = new URLSearchParams(searchParams);
    if (nextProjectId) {
      next.set('project', nextProjectId);
    } else {
      next.delete('project');
    }
    next.delete('artifact');
    next.delete('version');
    next.delete('compare');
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
    setSelectionRequest((value) => value + 1);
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

  const hasSelection =
    Boolean(selectedArtifact) &&
    Number.isFinite(selectedVersion) &&
    selectedVersion > 0;
  const selectedFamily = families.find(
    (family) => family.artifactId === selectedArtifact,
  );
  const selectionKey = hasSelection
    ? `${projectId}:${selectedArtifact}:${selectedVersion}`
    : '';

  useEffect(() => {
    if (
      selectionRequest === 0 ||
      !hasSelection ||
      handledSelectionRequest.current === selectionRequest
    ) {
      return;
    }
    handledSelectionRequest.current = selectionRequest;
    focusDetailElement(detailRef.current);
  }, [selectionRequest, hasSelection, selectionKey]);

  return (
    <section className="page">
      <PageHeader
        back={{ to: '/projects', label: 'Projects' }}
        title="Artifacts"
        description="Search artifact families, inspect lineage and provenance, review artifact versions, add ratings and revisions, preview supported content and compare versions."
      />

      {projectsError !== null && <ErrorNotice error={projectsError} />}

      <ArtifactFilters
        projectId={projectId}
        projects={projects}
        query={query}
        onProjectChange={setProject}
        onQueryChange={(value) => setQuery('q', value)}
      />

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
          <ArtifactFamilyList
            families={families}
            projectId={projectId}
            query={query}
            selectedArtifact={selectedArtifact}
            selectedVersion={selectedVersion}
            onSelectVersion={selectVersion}
          />

          <ArtifactDetailPane
            detailRef={detailRef}
            projectId={projectId}
            selectedArtifact={selectedArtifact}
            selectedVersion={selectedVersion}
            versions={selectedFamily?.versions ?? []}
            compareVersion={compareVersion}
            actor={identity?.actor ?? null}
            scopes={identity?.scopes ?? null}
            permissions={identity?.permissions ?? null}
            onSelect={selectVersion}
            onCompareVersionChange={setCompareVersion}
            onReviewChanged={() => void loadFamilies(projectId, true)}
          />
        </div>
      )}
    </section>
  );
}
