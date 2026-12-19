import { useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { api, type ProjectSummary } from '../api/client';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  errorState,
  messageError,
  type ErrorState,
} from '../components/Feedback';
import { hasPermission, permissionRequiredText } from '../lib/permissions';
import { PageHeader } from '../components/PageHeader';
import { StatusBadge } from '../components/StatusBadge';
import { when } from '../lib/format';

const PAGE_SIZE = 50;
// One extra row tells us whether a next page exists without an empty fetch.
const FETCH_LIMIT = PAGE_SIZE + 1;

function pageOf(list: ProjectSummary[]) {
  return {
    projects: list.slice(0, PAGE_SIZE),
    hasMore: list.length > PAGE_SIZE,
  };
}

export function ProjectsPage() {
  const [projects, setProjects] = useState<ProjectSummary[]>([]);
  const [includeArchived, setIncludeArchived] = useState(false);
  const [hasMore, setHasMore] = useState(false);
  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [error, setError] = useState<ErrorState | null>(null);
  const [loadMoreError, setLoadMoreError] = useState<ErrorState | null>(null);
  const [loading, setLoading] = useState(true);
  const [loadingMore, setLoadingMore] = useState(false);
  const [busy, setBusy] = useState(false);
  const [scopes, setScopes] = useState<string[] | null>(null);
  const [permissions, setPermissions] = useState<string[] | null>(null);
  const formRef = useRef({ name, description });
  formRef.current = { name, description };
  const listRequest = useRef(0);
  const alive = useRef(true);
  const loadMoreBusy = useRef(false);

  const startListRequest = () => {
    const request = ++listRequest.current;
    setLoading(true);
    setLoadMoreError(null);
    setLoadingMore(false);
    loadMoreBusy.current = false;
    return request;
  };

  const applyFirstPage = (list: ProjectSummary[]) => {
    const page = pageOf(list);
    setProjects(page.projects);
    setHasMore(page.hasMore);
  };

  const fetchFirstPage = (showArchived: boolean) =>
    api.listProjects(showArchived, FETCH_LIMIT, 0);

  const load = async (showArchived = includeArchived) => {
    const request = startListRequest();
    setError(null);
    try {
      const list = await fetchFirstPage(showArchived);
      if (!alive.current || request !== listRequest.current) {
        return;
      }
      applyFirstPage(list);
    } catch (cause) {
      if (alive.current && request === listRequest.current) {
        setError(errorState(cause, () => void load(showArchived)));
      }
    } finally {
      if (alive.current && request === listRequest.current) {
        setLoading(false);
      }
    }
  };

  useEffect(() => {
    alive.current = true;
    api
      .me()
      .then((identity) => {
        if (alive.current) {
          setScopes(Array.isArray(identity.scopes) ? identity.scopes : null);
          setPermissions(
            Array.isArray(identity.permissions) ? identity.permissions : null,
          );
        }
      })
      .catch(() => {
        // Keep the create form available when the session cannot be read.
      });
    return () => {
      alive.current = false;
      listRequest.current += 1;
    };
  }, []);

  useEffect(() => {
    void load(includeArchived);
  }, [includeArchived]);

  const loadMore = async () => {
    if (
      !alive.current ||
      loadMoreBusy.current ||
      loading ||
      !hasMore
    ) {
      return;
    }
    const request = listRequest.current;
    const offset = projects.length;
    loadMoreBusy.current = true;
    setLoadingMore(true);
    setLoadMoreError(null);
    try {
      const next = await api.listProjects(includeArchived, FETCH_LIMIT, offset);
      if (!alive.current || request !== listRequest.current) {
        return;
      }
      const page = pageOf(next);
      setProjects((current) => {
        const known = new Set(current.map((project) => project.projectId));
        return [
          ...current,
          ...page.projects.filter((project) => !known.has(project.projectId)),
        ];
      });
      setHasMore(page.hasMore);
    } catch (cause) {
      if (alive.current && request === listRequest.current) {
        setLoadMoreError(errorState(cause, () => void loadMore()));
      }
    } finally {
      if (alive.current && request === listRequest.current) {
        setLoadingMore(false);
        loadMoreBusy.current = false;
      }
    }
  };

  const canCreate =
    scopes === null ||
    hasPermission(permissions, scopes, 'project.create', 'run');

  const create = async () => {
    if (!canCreate) {
      return;
    }
    const values = {
      name: formRef.current.name.trim(),
      description: formRef.current.description.trim() || null,
    };
    if (!values.name) {
      setError(messageError('A project name is required.'));
      return;
    }

    setBusy(true);
    setError(null);
    try {
      await api.createProject(values);
      setName('');
      setDescription('');
    } catch (cause) {
      setError(errorState(cause, () => void create()));
      setBusy(false);
      return;
    }

    let request = 0;
    try {
      request = startListRequest();
      const list = await fetchFirstPage(includeArchived);
      if (alive.current && request === listRequest.current) {
        applyFirstPage(list);
      }
    } catch (cause) {
      if (alive.current && request === listRequest.current) {
        setError(errorState(cause, () => void load(includeArchived)));
      }
    } finally {
      if (alive.current) {
        setBusy(false);
        if (request === listRequest.current) {
          setLoading(false);
        }
      }
    }
  };

  return (
    <section className="page">
      <PageHeader
        title="Projects"
        description="Bodies of work that own their runs and artifacts."
      />

      {error !== null && <ErrorNotice error={error} />}

      {canCreate ? (
        <form
          className="card"
          aria-busy={busy}
          onSubmit={(event) => {
            event.preventDefault();
            void create();
          }}
        >
          <h2>New project</h2>
          <label className="field">
            <span>Name</span>
            <input
              required
              maxLength={200}
              value={name}
              onChange={(event) => setName(event.target.value)}
            />
          </label>
          <label className="field">
            <span>Description</span>
            <textarea
              rows={3}
              maxLength={2000}
              value={description}
              onChange={(event) => setDescription(event.target.value)}
            />
          </label>
          <BusyButton type="submit" className="primary" busy={busy} busyLabel="Creating…">
            Create project
          </BusyButton>
        </form>
      ) : (
        <PermissionDenied>
          {permissionRequiredText(
            'Creating a project',
            'project.create',
            permissions,
          ) ?? 'Creating a project needs run access.'}
        </PermissionDenied>
      )}

      <label className="field inline">
        <input
          type="checkbox"
          checked={includeArchived}
          onChange={(event) => setIncludeArchived(event.target.checked)}
        />
        <span>Show archived projects</span>
      </label>

      {loading ? (
        <LoadingState label="Loading projects…" />
      ) : projects.length === 0 ? (
        error === null && (
          <EmptyState>
            {includeArchived
              ? 'No projects yet.'
              : canCreate
                ? 'No active projects. Create one above.'
                : 'No active projects.'}
          </EmptyState>
        )
      ) : (
        <>
          <div
            className="table-wrap"
            role="region"
            aria-label="Projects table"
            tabIndex={0}
          >
            <table className="table">
              <thead>
                <tr>
                  <th>Status</th>
                  <th>Name</th>
                  <th>Runs</th>
                  <th>Updated</th>
                </tr>
              </thead>
              <tbody>
                {projects.map((project) => (
                  <tr key={project.projectId}>
                    <td>
                      <StatusBadge status={project.status} />
                    </td>
                    <td>
                      <Link to={`/projects/${project.projectId}`}>{project.name}</Link>
                      {project.description && (
                        <span className="muted small"> {project.description}</span>
                      )}
                    </td>
                    <td>{project.runCount}</td>
                    <td className="muted">{when(project.updatedAt)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          {loadMoreError !== null && <ErrorNotice error={loadMoreError} />}
          <div className="pagination">
            <p className="muted small">
              Showing {projects.length} project
              {projects.length === 1 ? '' : 's'}.
            </p>
            {hasMore && (
              <BusyButton
                busy={loadingMore}
                busyLabel="Loading more…"
                onClick={() => void loadMore()}
              >
                Load more projects
              </BusyButton>
            )}
          </div>
        </>
      )}
    </section>
  );
}
