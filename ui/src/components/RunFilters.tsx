import type { ProjectSummary, WorkflowSummary } from '../api/client';
import { BusyButton } from './Feedback';

const STATUS_OPTIONS = [
  { value: 'queued', label: 'Queued' },
  { value: 'running', label: 'Running' },
  { value: 'waiting_for_approval', label: 'Waiting for approval' },
  { value: 'succeeded', label: 'Succeeded' },
  { value: 'failed', label: 'Failed' },
  { value: 'cancelled', label: 'Cancelled' },
];

interface RunFiltersProps {
  projectId: string;
  projects: ProjectSummary[];
  workflow: string;
  packages: WorkflowSummary[];
  status: string;
  loading: boolean;
  hasFilters: boolean;
  onFilterChange: (
    name: 'project' | 'status' | 'workflow',
    value: string,
  ) => void;
  onRefresh: () => void;
  onClear: () => void;
}

export function RunFilters({
  projectId,
  projects,
  workflow,
  packages,
  status,
  loading,
  hasFilters,
  onFilterChange,
  onRefresh,
  onClear,
}: RunFiltersProps) {
  const workflowInList = packages.some(
    (item) => `${item.id}@${item.version}` === workflow,
  );
  const projectInList = projects.some(
    (item) => item.projectId === projectId,
  );

  return (
    <form
      className="card runs-filters"
      aria-label="Run filters"
      onSubmit={(event) => {
        event.preventDefault();
        onRefresh();
      }}
    >
      <label className="field">
        <span>Project</span>
        <select
          value={projectId}
          onChange={(event) => onFilterChange('project', event.target.value)}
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
          onChange={(event) => onFilterChange('workflow', event.target.value)}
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
          onChange={(event) => onFilterChange('status', event.target.value)}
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
        <button type="button" onClick={onClear} disabled={!hasFilters}>
          Clear filters
        </button>
      </div>
    </form>
  );
}
