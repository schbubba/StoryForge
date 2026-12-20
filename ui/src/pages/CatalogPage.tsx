import { useEffect, useRef, useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import {
  api,
  type Diagnostic,
  type ProjectSummary,
  type WorkflowDetail,
  type WorkflowSummary,
} from '../api/client';
import {
  EmptyState,
  ErrorNotice,
  LoadingState,
  type ErrorState,
} from '../components/Feedback';
import { PageHeader } from '../components/PageHeader';
import { PackageDiagnostics } from '../components/PackageDiagnostics';
import { WorkflowPackageList } from '../components/WorkflowPackageList';
import { WorkflowPackageReference } from '../components/WorkflowPackageReference';
import { WorkflowPackageScopeLabel } from '../components/WorkflowPackageScopeLabel';
import { WorkflowPackageTags } from '../components/WorkflowPackageTags';
import { WorkflowRunForm } from '../components/WorkflowRunForm';
import { focusDetailElement } from '../lib/detailFocus';
import { workflowErrorState } from '../lib/workflowErrors';
import {
  SessionPermissionsBoundary,
  useSessionPermissions,
} from '../lib/sessionPermissions';

export function CatalogPage() {
  return (
    <SessionPermissionsBoundary>
      <CatalogPageContent />
    </SessionPermissionsBoundary>
  );
}

function CatalogPageContent() {
  const { can } = useSessionPermissions();
  const canBuild = can('workflow.write', 'admin');
  const [search] = useSearchParams();
  const [packages, setPackages] = useState<WorkflowSummary[]>([]);
  const [projects, setProjects] = useState<ProjectSummary[]>([]);
  const [projectId, setProjectId] = useState(search.get('project') ?? '');
  const [diagnostics, setDiagnostics] = useState<Diagnostic[]>([]);
  const [selected, setSelected] = useState<WorkflowDetail | null>(null);
  const [error, setError] = useState<ErrorState | null>(null);
  const [loading, setLoading] = useState(true);
  const [openingId, setOpeningId] = useState<string | null>(null);
  const uploadId = search.get('upload');
  const alive = useRef(true);
  const loadRequest = useRef(0);
  const detailHeadingRef = useRef<HTMLHeadingElement>(null);
  const focusDetailOnOpen = useRef(false);

  const load = async () => {
    if (!alive.current) {
      return;
    }
    const request = ++loadRequest.current;
    setLoading(true);
    setError(null);
    try {
      const [response, list] = await Promise.all([
        api.listWorkflows(),
        api.listProjects(false, 200),
      ]);
      const requested = search.get('project');
      let available = list;
      if (requested && !list.some((project) => project.projectId === requested)) {
        try {
          const detail = await api.getProject(requested);
          if (detail.project.status === 'active') {
            available = [
              {
                projectId: detail.project.projectId,
                name: detail.project.name,
                description: detail.project.description ?? null,
                status: detail.project.status,
                runCount: 0,
                createdAt: detail.project.createdAt,
                updatedAt: detail.project.updatedAt,
              },
              ...list,
            ];
          }
        } catch {
          // Keep the active list when the requested project is missing or archived.
        }
      }
      if (!alive.current || request !== loadRequest.current) {
        return;
      }
      setPackages(response.packages);
      setDiagnostics(response.diagnostics);
      setProjects(available);
      setProjectId((current) =>
        available.some((project) => project.projectId === current) ? current : '',
      );
    } catch (cause) {
      if (alive.current && request === loadRequest.current) {
        setError(workflowErrorState(cause, () => void load()));
      }
    } finally {
      if (alive.current && request === loadRequest.current) {
        setLoading(false);
      }
    }
  };

  useEffect(() => {
    alive.current = true;
    void load();
    return () => {
      alive.current = false;
      loadRequest.current += 1;
    };
  }, []);

  const open = async (summary: WorkflowSummary) => {
    setOpeningId(`${summary.id}@${summary.version}`);
    setError(null);
    setSelected(null);
    try {
      const detail = await api.getWorkflow(summary.id, summary.version);
      if (!alive.current) {
        return;
      }
      focusDetailOnOpen.current = true;
      setSelected(detail);
    } catch (cause) {
      if (alive.current) {
        setError(workflowErrorState(cause, () => void open(summary)));
      }
    } finally {
      if (alive.current) {
        setOpeningId(null);
      }
    }
  };

  useEffect(() => {
    if (!selected || !focusDetailOnOpen.current) {
      return;
    }
    focusDetailOnOpen.current = false;
    focusDetailElement(detailHeadingRef.current);
  }, [selected]);

  return (
    <section className="page">
      <PageHeader
        title="Workflows"
        description="Packages available to the active organization."
        actions={
          <>
            {canBuild && <Link to="/workflow-builder">New workflow</Link>}
            <Link
              to={
                selected
                  ? `/runs?workflow=${encodeURIComponent(`${selected.id}@${selected.version}`)}`
                  : '/runs'
              }
            >
              Recent runs
            </Link>
          </>
        }
      />

      {error !== null && <ErrorNotice error={error} />}

      {loading && packages.length === 0 ? (
        <LoadingState label="Loading workflows…" />
      ) : error !== null && packages.length === 0 ? null : (
        <div className="catalog">
          <WorkflowPackageList
            packages={packages}
            selected={selected}
            openingId={openingId}
            showEmptyState={error === null}
            onOpen={(item) => void open(item)}
          />

          {selected ? (
            <article className="card package-detail">
              <h2 ref={detailHeadingRef} tabIndex={-1}>
                {selected.name}
              </h2>
              <p className="muted">
                {selected.id}@{selected.version} · {selected.schema} · {selected.runtimeContract}
              </p>
              <p>
                <WorkflowPackageScopeLabel scope={selected.scope} />
              </p>
              <p>{selected.description}</p>
              <WorkflowPackageTags
                category={selected.category}
                subcategory={selected.subcategory}
              />
              {canBuild && (
                <p>
                  <Link
                    to={`/workflow-builder?copy=${encodeURIComponent(`${selected.id}@${selected.version}`)}`}
                  >
                    Copy this package to this organization's workflow builder
                  </Link>
                </p>
              )}
              <WorkflowPackageReference
                workflow={selected}
                parts={['metadata']}
              />
              <WorkflowRunForm
                key={`${selected.id}@${selected.version}`}
                workflow={selected}
                projects={projects}
                projectId={projectId}
                uploadId={uploadId}
                onProjectChange={setProjectId}
                onError={(next) => setError(next)}
              >
                <WorkflowPackageReference
                  workflow={selected}
                  parts={['outputs']}
                />
              </WorkflowRunForm>
              <WorkflowPackageReference
                workflow={selected}
                parts={['models', 'steps']}
              />
            </article>
          ) : (
            <EmptyState>Select a package to see its inputs and steps.</EmptyState>
          )}
        </div>
      )}

      <PackageDiagnostics diagnostics={diagnostics} />
    </section>
  );
}
