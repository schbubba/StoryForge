import { useEffect, useRef, useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import {
  api,
  type BatchSummary,
  type ProjectSummary,
} from '../api/client';
import { BatchCreateForm } from '../components/BatchCreateForm';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  errorState,
  type ErrorState,
} from '../components/Feedback';
import { hasPermission, permissionRequiredText } from '../lib/permissions';
import { PageHeader } from '../components/PageHeader';
import { StatusBadge } from '../components/StatusBadge';
import { when } from '../lib/format';
import { batchIsActive } from '../lib/runs';

const PAGE_SIZE = 50;
const FETCH_LIMIT = PAGE_SIZE + 1;

const STATUS_OPTIONS = [
  { value: 'queued', label: 'Queued' },
  { value: 'running', label: 'Running' },
  { value: 'succeeded', label: 'Succeeded' },
  { value: 'failed', label: 'Failed' },
  { value: 'cancelled', label: 'Cancelled' },
  { value: 'partial', label: 'Partial' },
  { value: 'empty', label: 'Empty' },
];

function pageOf(list: BatchSummary[]) {
  return {
    batches: list.slice(0, PAGE_SIZE),
    hasMore: list.length > PAGE_SIZE,
  };
}

export function BatchesPage() {
  const [search, setSearchParams] = useSearchParams();
  const projectId = search.get('project') ?? '';
  const status = search.get('status') ?? '';
  const [batches, setBatches] = useState<BatchSummary[]>([]);
  const [projects, setProjects] = useState<ProjectSummary[]>([]);
  const [hasMore, setHasMore] = useState(false);
  const [error, setError] = useState<ErrorState | null>(null);
  const [loadMoreError, setLoadMoreError] = useState<ErrorState | null>(null);
  const [loading, setLoading] = useState(true);
  const [loadingMore, setLoadingMore] = useState(false);
  const [projectsLoading, setProjectsLoading] = useState(true);
  const [scopes, setScopes] = useState<string[] | null>(null);
  const [permissions, setPermissions] = useState<string[] | null>(null);
  const createOpen = search.get('create') === '1';
  const alive = useRef(true);
  const listRequest = useRef(0);
  const loadMoreBusy = useRef(false);

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
      listRequest.current += 1;
    };
  }, []);

  useEffect(() => {
    if (!alive.current) {
      return;
    }
    void api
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
        // Keep start controls available when the session cannot be read.
      });
    void api
      .listProjects(false, 200)
      .then((result) => {
        if (alive.current) {
          setProjects(result);
        }
      })
      .catch(() => {
        // Keep the filter usable with a free-form project id in the URL.
      })
      .finally(() => {
        if (alive.current) {
          setProjectsLoading(false);
        }
      });
  }, []);

  const load = async () => {
    if (!alive.current) {
      return;
    }
    const request = ++listRequest.current;
    loadMoreBusy.current = false;
    setLoading(true);
    setLoadingMore(false);
    setLoadMoreError(null);
    setError(null);
    try {
      const list = await api.listBatches({
        limit: FETCH_LIMIT,
        offset: 0,
        projectId,
        status,
      });
      if (!alive.current || request !== listRequest.current) {
        return;
      }
      const page = pageOf(list);
      setBatches(page.batches);
      setHasMore(page.hasMore);
    } catch (cause) {
      if (alive.current && request === listRequest.current) {
        setError(errorState(cause, () => void load()));
      }
    } finally {
      if (alive.current && request === listRequest.current) {
        setLoading(false);
      }
    }
  };

  useEffect(() => {
    void load();
  }, [projectId, status]);

  const loadMore = async () => {
    if (!alive.current || loadMoreBusy.current || loading || !hasMore) {
      return;
    }
    const request = listRequest.current;
    const offset = batches.length;
    loadMoreBusy.current = true;
    setLoadingMore(true);
    setLoadMoreError(null);
    try {
      const list = await api.listBatches({
        limit: FETCH_LIMIT,
        offset,
        projectId,
        status,
      });
      if (!alive.current || request !== listRequest.current) {
        return;
      }
      const page = pageOf(list);
      setBatches((current) => {
        const known = new Set(current.map((batch) => batch.batchId));
        return [
          ...current,
          ...page.batches.filter((batch) => !known.has(batch.batchId)),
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

  const setFilter = (name: 'project' | 'status', value: string) => {
    const next = new URLSearchParams(search);
    if (value) {
      next.set(name, value);
    } else {
      next.delete(name);
    }
    setSearchParams(next, { replace: true });
  };

  const clearFilters = () => {
    const next = new URLSearchParams(search);
    next.delete('project');
    next.delete('status');
    setSearchParams(next, { replace: true });
  };

  const openCreate = () => {
    const next = new URLSearchParams(search);
    next.set('create', '1');
    setSearchParams(next, { replace: true });
  };

  const closeCreate = () => {
    const next = new URLSearchParams(search);
    next.delete('create');
    setSearchParams(next, { replace: true });
  };

  const canStart =
    scopes === null ||
    hasPermission(permissions, scopes, 'workflow.execute', 'run');
  const hasFilters = Boolean(projectId || status);
  const activeCount = batches.filter((batch) => batchIsActive(batch.status)).length;
  const projectInList = projects.some((item) => item.projectId === projectId);

  return (
    <section className="page">
      <PageHeader
        title="Batches"
        description="Groups of child runs started together from one workflow."
        actions={
          !createOpen && canStart ? (
            <BusyButton onClick={openCreate}>Start batch</BusyButton>
          ) : undefined
        }
      />

      {error !== null && <ErrorNotice error={error} />}

      {createOpen && canStart && (
        <BatchCreateForm
          projects={projects}
          projectsLoading={projectsLoading}
          onClose={closeCreate}
        />
      )}

      {createOpen && scopes !== null && !canStart && (
        <PermissionDenied>
          {permissionRequiredText(
            'Starting a batch',
            'workflow.execute',
            permissions,
          ) ?? 'Starting a batch needs run access.'}
        </PermissionDenied>
      )}

      <form
        className="card runs-filters"
        aria-label="Batch filters"
        onSubmit={(event) => {
          event.preventDefault();
          void load();
        }}
      >
        <label className="field">
          <span>Project</span>
          <select
            value={projectId}
            onChange={(event) => setFilter('project', event.target.value)}
          >
            <option value="">All projects</option>
            {projectId && !projectInList && (
              <option key="current-project" value={projectId}>
                {projectId}
              </option>
            )}
            {projects.map((project) => (
              <option key={project.projectId} value={project.projectId}>
                {project.name}
              </option>
            ))}
          </select>
        </label>
        <label className="field">
          <span>Status</span>
          <select
            value={status}
            onChange={(event) => setFilter('status', event.target.value)}
          >
            <option value="">Any status</option>
            {STATUS_OPTIONS.map((option) => (
              <option key={option.value} value={option.value}>
                {option.label}
              </option>
            ))}
          </select>
        </label>
        <div className="actions">
          <BusyButton type="submit" busy={loading} busyLabel="Refreshing…">
            Refresh
          </BusyButton>
          <button type="button" onClick={clearFilters} disabled={!hasFilters}>
            Clear filters
          </button>
        </div>
      </form>

      {activeCount > 0 && (
        <p className="notice notice-warning" role="status">
          {activeCount} active batch{activeCount === 1 ? '' : 'es'} in this list.
        </p>
      )}

      {loading && batches.length === 0 ? (
        <LoadingState label="Loading batches…" />
      ) : batches.length === 0 ? (
        error === null &&
        (hasFilters ? (
          <EmptyState>No batches match these filters.</EmptyState>
        ) : (
          <div className="empty-state">
            <p className="muted">No batches yet.</p>
            {!createOpen && canStart && (
              <div className="actions">
                <button type="button" onClick={openCreate}>
                  Start a batch
                </button>
              </div>
            )}
          </div>
        ))
      ) : (
        <>
          <div
            className="table-wrap"
            role="region"
            aria-label="Batches table"
            tabIndex={0}
          >
            <table className="table">
              <thead>
                <tr>
                  <th>Status</th>
                  <th>Workflow</th>
                  <th>Project</th>
                  <th>Batch</th>
                  <th>Runs</th>
                  <th>Created</th>
                </tr>
              </thead>
              <tbody>
                {batches.map((batch) => (
                  <tr
                    key={batch.batchId}
                    className={
                      batchIsActive(batch.status) ? 'run-row active' : 'run-row'
                    }
                  >
                    <td>
                      <StatusBadge status={batch.status} />
                      {batchIsActive(batch.status) && (
                        <span className="tag active-tag">Active</span>
                      )}
                    </td>
                    <td>
                      {batch.workflowId}@{batch.workflowVersion}
                    </td>
                    <td>
                      <Link to={`/projects/${encodeURIComponent(batch.projectId)}`}>
                        {batch.projectId}
                      </Link>
                    </td>
                    <td>
                      <Link to={`/batches/${encodeURIComponent(batch.batchId)}`}>
                        {batch.batchId}
                      </Link>
                    </td>
                    <td>{batch.runCount}</td>
                    <td className="muted">{when(batch.createdAt)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          {loadMoreError !== null && <ErrorNotice error={loadMoreError} />}
          <div className="pagination">
            <p className="muted small">
              Showing {batches.length} batch{batches.length === 1 ? '' : 'es'}.
            </p>
            {hasMore && (
              <BusyButton
                busy={loadingMore}
                busyLabel="Loading…"
                onClick={() => void loadMore()}
              >
                Load more
              </BusyButton>
            )}
          </div>
        </>
      )}
    </section>
  );
}
