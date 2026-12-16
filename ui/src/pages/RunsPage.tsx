import { useEffect, useRef, useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import {
  api,
  isActive,
  type ProjectSummary,
  type WorkflowRunSummary,
  type WorkflowSummary,
} from '../api/client';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
  errorState,
  type ErrorState,
} from '../components/Feedback';
import { PageHeader } from '../components/PageHeader';
import { StatusBadge } from '../components/StatusBadge';
import { oneLine, when } from '../lib/format';

const PAGE_SIZE = 50;
const FETCH_LIMIT = PAGE_SIZE + 1;

const STATUS_OPTIONS = [
  { value: 'queued', label: 'Queued' },
  { value: 'running', label: 'Running' },
  { value: 'waiting_for_approval', label: 'Waiting for approval' },
  { value: 'succeeded', label: 'Succeeded' },
  { value: 'failed', label: 'Failed' },
  { value: 'cancelled', label: 'Cancelled' },
];

function pageOf(list: WorkflowRunSummary[]) {
  return {
    runs: list.slice(0, PAGE_SIZE),
    hasMore: list.length > PAGE_SIZE,
  };
}

export function RunsPage() {
  const [search, setSearchParams] = useSearchParams();
  const queryString = search.toString();
  const workflow = search.get('workflow') ?? '';
  const projectId = search.get('project') ?? '';
  const status = search.get('status') ?? '';
  const [workflowId, workflowVersion] = workflow ? workflow.split('@') : [];
  const [runs, setRuns] = useState<WorkflowRunSummary[]>([]);
  const [projects, setProjects] = useState<ProjectSummary[]>([]);
  const [packages, setPackages] = useState<WorkflowSummary[]>([]);
  const [hasMore, setHasMore] = useState(false);
  const [error, setError] = useState<ErrorState | null>(null);
  const [loadMoreError, setLoadMoreError] = useState<ErrorState | null>(null);
  const [loading, setLoading] = useState(true);
  const [loadingMore, setLoadingMore] = useState(false);
  const alive = useRef(true);
  const listRequest = useRef(0);
  const loadMoreBusy = useRef(false);
  const pollBusy = useRef(false);
  const loadingRef = useRef(true);
  loadingRef.current = loading;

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
    void Promise.allSettled([
      api.listProjects(false, 200),
      api.listWorkflows(),
    ]).then(([projectResult, workflowResult]) => {
      if (!alive.current) {
        return;
      }
      if (projectResult.status === 'fulfilled') {
        setProjects(projectResult.value);
      }
      if (workflowResult.status === 'fulfilled') {
        setPackages(workflowResult.value.packages ?? []);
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
      const list = await api.listRuns({
        limit: FETCH_LIMIT,
        offset: 0,
        workflowId,
        workflowVersion,
        projectId,
        status,
      });
      if (!alive.current || request !== listRequest.current) {
        return;
      }
      const page = pageOf(list);
      setRuns(page.runs);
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
  }, [queryString]);

  const loadMore = async () => {
    if (!alive.current || loadMoreBusy.current || loading || !hasMore) {
      return;
    }
    const request = listRequest.current;
    const offset = runs.length;
    loadMoreBusy.current = true;
    setLoadingMore(true);
    setLoadMoreError(null);
    try {
      const list = await api.listRuns({
        limit: FETCH_LIMIT,
        offset,
        workflowId,
        workflowVersion,
        projectId,
        status,
      });
      if (!alive.current || request !== listRequest.current) {
        return;
      }
      const page = pageOf(list);
      setRuns((current) => {
        const known = new Set(current.map((run) => run.runId));
        return [
          ...current,
          ...page.runs.filter((run) => !known.has(run.runId)),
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

  const refreshActive = async () => {
    if (
      !alive.current ||
      loadingRef.current ||
      loadMoreBusy.current ||
      pollBusy.current
    ) {
      return;
    }
    pollBusy.current = true;
    const request = listRequest.current;
    try {
      const list = await api.listRuns({
        limit: PAGE_SIZE,
        offset: 0,
        workflowId,
        workflowVersion,
        projectId,
        status,
      });
      if (!alive.current || request !== listRequest.current) {
        return;
      }
      const latest = list.slice(0, PAGE_SIZE);
      const latestById = new Map(latest.map((run) => [run.runId, run]));
      setRuns((current) => {
        const known = new Set(current.map((run) => run.runId));
        const fresh = latest.filter((run) => !known.has(run.runId));
        const updated = current.map((run) => latestById.get(run.runId) ?? run);
        return fresh.length > 0 ? [...fresh, ...updated] : updated;
      });
    } catch {
      // Keep the loaded rows when a background refresh fails.
    } finally {
      pollBusy.current = false;
    }
  };

  const hasActive = runs.some((run) => isActive(run.status));
  useEffect(() => {
    if (!hasActive) {
      return;
    }
    const timer = setInterval(() => void refreshActive(), 2000);
    return () => clearInterval(timer);
  }, [hasActive, queryString]);

  const setFilter = (name: 'project' | 'status' | 'workflow', value: string) => {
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
    next.delete('workflow');
    setSearchParams(next, { replace: true });
  };

  const hasFilters = Boolean(workflow || projectId || status);
  const activeCount = runs.filter((run) => isActive(run.status)).length;
  const workflowInList = packages.some(
    (item) => `${item.id}@${item.version}` === workflow,
  );
  const projectInList = projects.some((item) => item.projectId === projectId);

  return (
    <section className="page">
      <PageHeader
        title="Runs"
        description={
          workflow
            ? `Recent runs for ${workflow}.`
            : 'Recent workflow runs on this host.'
        }
      />

      {error !== null && <ErrorNotice error={error} />}

      <form
        className="card runs-filters"
        aria-label="Run filters"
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
          <span>Workflow</span>
          <select
            value={workflow}
            onChange={(event) => setFilter('workflow', event.target.value)}
          >
            <option value="">All workflows</option>
            {workflow && !workflowInList && (
              <option key="current-workflow" value={workflow}>
                {workflow}
              </option>
            )}
            {packages.map((item) => {
              const value = `${item.id}@${item.version}`;
              return (
                <option key={value} value={value}>
                  {item.name} ({value})
                </option>
              );
            })}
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
          <BusyButton
            type="submit"
            busy={loading}
            busyLabel="Refreshing…"
          >
            Refresh
          </BusyButton>
          <button
            type="button"
            onClick={clearFilters}
            disabled={!hasFilters}
          >
            Clear filters
          </button>
        </div>
      </form>

      {activeCount > 0 && (
        <p className="notice notice-warning" role="status">
          {activeCount} active run{activeCount === 1 ? '' : 's'} in this list.
        </p>
      )}

      {loading && runs.length === 0 ? (
        <LoadingState label="Loading runs…" />
      ) : runs.length === 0 ? (
        error === null && (
          <EmptyState>
            {hasFilters
              ? 'No runs match these filters.'
              : 'No runs yet. Start one from the workflow catalog.'}
          </EmptyState>
        )
      ) : (
        <>
          <div
            className="table-wrap"
            role="region"
            aria-label="Runs table"
            tabIndex={0}
          >
            <table className="table">
              <thead>
                <tr>
                  <th>Status</th>
                  <th>Workflow</th>
                  <th>Project</th>
                  <th>Run</th>
                  <th>Error</th>
                  <th>Updated</th>
                </tr>
              </thead>
              <tbody>
                {runs.map((run) => (
                  <tr
                    key={run.runId}
                    className={isActive(run.status) ? 'run-row active' : 'run-row'}
                  >
                    <td>
                      <StatusBadge status={run.status} />
                      {isActive(run.status) && (
                        <span className="tag active-tag">Active</span>
                      )}
                    </td>
                    <td>
                      {run.workflowId}@{run.workflowVersion}
                    </td>
                    <td>
                      {run.projectId ? (
                        <Link to={`/projects/${encodeURIComponent(run.projectId)}`}>
                          {run.projectId}
                        </Link>
                      ) : (
                        <span className="muted">—</span>
                      )}
                    </td>
                    <td>
                      <Link to={`/runs/${encodeURIComponent(run.runId)}`}>
                        {run.runId}
                      </Link>
                    </td>
                    <td className="muted">
                      {run.error ? oneLine(run.error) : '—'}
                    </td>
                    <td className="muted">{when(run.updatedAt)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          {loadMoreError !== null && <ErrorNotice error={loadMoreError} />}
          <div className="pagination">
            <p className="muted small">
              Showing {runs.length} run{runs.length === 1 ? '' : 's'}.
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
